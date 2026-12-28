using System.Diagnostics;
using System.Security.Cryptography;

namespace Snet.Deploy;

/// <summary>预检一个文件或目录树，逐个以临时文件传输并提交，失败时保留已成功提交的文件。</summary>
/// <param name="source">只读取内容的发送端。</param>
/// <param name="destination">创建临时文件并执行改名的接收端。</param>
/// <param name="options">来自当前队列项的界面交互约定。</param>
internal sealed class TransferBatch(TransferStore source, TransferStore destination, TransferOptions options)
{
    private readonly List<(string Source, TransferFileState State, TransferStamp? Partial)> files = [];
    private readonly TransferCheckpoint? checkpoint = options.Checkpoint;
    private readonly bool recovering = options.Checkpoint?.Planned == true;
    private readonly byte[] buffer = new byte[64 * 1024];
    private readonly Stopwatch progressClock = new();
    private long total;
    private long completed;
    private int directories;
    private int skipped;

    /// <summary>先确认目录、同名选择和可用空间，再逐项检查写权限并流式传输。</summary>
    /// <param name="path">顶层文件或本机目录的完整路径。</param>
    /// <param name="folder">接收端根目录。</param>
    /// <param name="token">中断整个条目的令牌。</param>
    /// <returns>当前条目的完成与跳过统计，单个文件显示实际保存名称。</returns>
    internal async Task<TransferResult> RunAsync(string path, string folder, CancellationToken token)
    {
        await ResumeAsync(token);
        await destination.DirectoryAsync(folder, !destination.Local && !recovering, token);
        await PlanAsync(path, folder, token);
        bool spaceKnown = true;
        if (files.Count > 0 && destination.Local)
            await destination.CheckSpaceAsync(folder, total - completed, token);
        else if (files.Count > 0)
        {
            // 接收目录内部也可能有挂载点。只统计仍需提交的目标，不能把整棵树计入顶层分区。
            using var check = CancellationTokenSource.CreateLinkedTokenSource(token, options.PauseToken);
            var folders = UploadSpace.Plan(files, check.Token);
            spaceKnown = await destination.CheckUploadSpaceAsync(folders, check.Token);
        }
        string name = Path.GetFileName(path);
        Report(name);
        if (checkpoint != null && options.Journal != null)
        {
            // 在首字节写入前一次性保存目录树与分片名，避免每传一个块都重写整个目录清单。
            foreach (var file in files)
                if (file.State.Committed == null)
                    file.State.ReservedId = file.State.TemporaryId ?? Guid.NewGuid();
            checkpoint.InFlight = true;
            options.Journal.Save(checkpoint);
        }
        foreach (var file in files)
        {
            await ResumeAsync(token);
            name = Path.GetFileName(file.State.Path);
            if (file.State.Committed == null)
                await WriteAsync(file.Source, file.State, file.Partial, token);
        }
        Report(name);
        if (checkpoint != null)
            options.Journal?.Remove(checkpoint.Id);
        var summary = directories == 0 && skipped > 0
            ? Translate("已跳过同名文件，保留原件。", "Skipped the existing file and kept the original.")
            : Translate($"完成 {files.Count} 个文件，{directories} 个文件夹，跳过 {skipped} 个文件。",
                $"Files completed: {files.Count}, folders: {directories}, skipped: {skipped}.");
        if (!spaceKnown)
            summary += Translate(" 部分目标无法预查可用空间，已按实际写入结果确认。", " Some targets did not report free space. Writes were checked directly.");
        return new(files.Count, skipped, (directories == 0 ? name : Path.GetFileName(path)) + " · " + summary);
    }

    /// <summary>首次传输建立目录及清单。恢复已有计划时只读核对原目录树，拒绝新增、缺失和链接。</summary>
    /// <param name="path">最外层文件或目录。</param>
    /// <param name="folder">接收端父目录。</param>
    /// <param name="token">取消枚举、元数据检查和冲突对话的令牌。</param>
    /// <returns>预检全部路径后完成的任务。</returns>
    private async Task PlanAsync(string path, string folder, CancellationToken token)
    {
        var pending = new Stack<(string Path, string Folder)>();
        pending.Push((path, folder));
        while (pending.TryPop(out var item))
        {
            await ResumeAsync(token);
            var name = Path.GetFileName(item.Path);
            var target = destination.Child(item.Folder, name);
            if (source.Local && Directory.Exists(item.Path))
            {
                TransferStore.RejectLinks(item.Path);
                if (recovering && !checkpoint!.Directories.Contains(item.Path))
                    throw Changed(item.Path);
                if (!recovering)
                    checkpoint?.Directories.Add(item.Path);
                await destination.DirectoryAsync(target, !recovering, token);
                directories++;
                foreach (string child in Directory.EnumerateFileSystemEntries(item.Path))
                {
                    await ResumeAsync(token);
                    pending.Push((child, target));
                }
                continue;
            }
            var stamp = await source.StatAsync(item.Path, token) ?? throw new FileNotFoundException(item.Path);
            if (checkpoint != null && checkpoint.Files.TryGetValue(item.Path, out var saved))
            {
                await RestoreAsync(item.Path, item.Folder, stamp, saved, token);
                continue;
            }
            if (checkpoint?.Planned == true)
                throw Changed(item.Path);
            var previous = await destination.StatAsync(target, token);
            if (previous != null)
            {
                switch (await options.ResolveConflict(target, token))
                {
                    case ConflictChoice.Skip:
                        checkpoint?.Files.Add(item.Path, new(target, stamp, previous, true));
                        skipped++;
                        continue;
                    case ConflictChoice.KeepBoth:
                        target = await UnusedPathAsync(item.Path, item.Folder, name, token);
                        previous = null;
                        break;
                    case ConflictChoice.Overwrite:
                        break;
                    default:
                        throw new OperationCanceledException(token);
                }
            }
            total = checked(total + stamp.Length);
            var state = new TransferFileState(target, stamp, previous);
            checkpoint?.Files.Add(item.Path, state);
            files.Add((item.Path, state, null));
        }
        token.ThrowIfCancellationRequested();
        if (checkpoint != null)
        {
            if (files.Count + skipped != checkpoint.Files.Count || directories != checkpoint.Directories.Count)
                throw Changed(path);
            checkpoint.Planned = true;
        }
    }

    /// <summary>报告无法继续的文件，保留已有数据供用户检查。</summary>
    /// <param name="path">与断点不一致的文件。</param>
    /// <returns>说明需要重新选择传输的错误。</returns>
    private static IOException Changed(string path) => new(Translate(
        "来源、目标或临时文件与断点不符。请检查文件，或移除任务后重新传输。",
        "Source, destination or partial file no longer matches. Check the files or remove the task and start again.") + " " + path);

    /// <summary>重新验证上次选择的目录、原件和分片，只统计仍需写入的空间。</summary>
    /// <param name="path">重新枚举得到的来源。</param>
    /// <param name="folder">由本次枚举重建的目标父目录。</param>
    /// <param name="stamp">当前来源的元数据。</param>
    /// <param name="saved">上次预检的文件状态。</param>
    /// <param name="token">中断远端预检的令牌。</param>
    /// <returns>该条目加入续传计划后的任务。</returns>
    private async Task RestoreAsync(string path, string folder, TransferStamp stamp, TransferFileState saved, CancellationToken token)
    {
        if (saved.Stamp != stamp || destination.Child(folder, Path.GetFileName(saved.Path)) != saved.Path)
            throw Changed(path);
        if (saved.Skipped)
        {
            skipped++;
            return;
        }
        var current = await destination.StatAsync(saved.Path, token);
        TransferStamp? partial = null;
        if (saved.Committed == null && (saved.TemporaryId ?? saved.ReservedId) is { } id)
        {
            var temp = destination.PartialPath(saved.Path, id);
            partial = await destination.StatAsync(temp, token);
            if (partial != null && (partial.Length > stamp.Length || current != saved.Previous))
                throw Changed(temp);
            if (partial != null)
            {
                saved.TemporaryId = id;
                completed = checked(completed + partial.Length);
            }
        }
        if (saved.Committed != null || current != saved.Previous || partial == null && saved.TemporaryId != null)
        {
            // 进程可能正好在改名后退出。验证正式文件一致后跳过，不能再次覆盖它。
            if (current == null || current.Length != stamp.Length || saved.Committed != null && current != saved.Committed)
                throw Changed(saved.Path);
            await VerifyContentAsync(path, saved.Path, stamp, current, token);
            saved.Committed = current;
            saved.TemporaryId = null;
            completed = checked(completed + stamp.Length);
        }
        total = checked(total + stamp.Length);
        files.Add((path, saved, partial));
    }

    /// <summary>强制比对完整内容，校验期间任一端发生可检测变化均拒绝提交。</summary>
    /// <param name="path">发送端原文件。</param>
    /// <param name="target">待提交的完整分片或上次已提交的文件。</param>
    /// <param name="stamp">预检时的来源快照。</param>
    /// <param name="received">完整接收文件的快照。</param>
    /// <param name="token">取消摘要校验的令牌。</param>
    /// <returns>两端文件长度、摘要和状态均一致时完成。</returns>
    private async Task VerifyContentAsync(string path, string target, TransferStamp stamp, TransferStamp received, CancellationToken token)
    {
        var original = await source.PrefixHashAsync(path, stamp.Length, buffer, options, token);
        var actual = await destination.PrefixHashAsync(target, stamp.Length, buffer, options, token);
        if (received.Length != stamp.Length || !original.AsSpan().SequenceEqual(actual) ||
            await source.StatAsync(path, token) != stamp || await destination.StatAsync(target, token) != received)
            throw Changed(target);
    }

    /// <summary>选择带编号的空闲路径，并避开同一上传目录尚未传输的同名兄弟项。</summary>
    /// <param name="sourcePath">当前文件的源路径。</param>
    /// <param name="folder">接收文件的目录。</param>
    /// <param name="name">未加编号的原始文件名。</param>
    /// <param name="token">中断查找的令牌。</param>
    /// <returns>尚未被占用的完整目标路径。</returns>
    private async Task<string> UnusedPathAsync(string sourcePath, string folder, string name, CancellationToken token)
    {
        string extension = name.StartsWith('.') && name.LastIndexOf('.') == 0 ? "" : Path.GetExtension(name);
        string stem = name[..^extension.Length];
        for (int index = 1; ; index++)
        {
            await ResumeAsync(token);
            string renamed = $"{stem} ({index}){extension}";
            if (source.Local && directories > 0 && Path.Exists(Path.Combine(Path.GetDirectoryName(sourcePath)!, renamed)))
                continue;
            var candidate = destination.Child(folder, renamed);
            if (!await destination.ExistsAsync(candidate, token))
                return candidate;
        }
    }

    /// <summary>独占新建或核对分片后继续写入。暂停保留分片，普通取消清理未提交内容。</summary>
    /// <param name="path">源文件路径。</param>
    /// <param name="state">当前文件的来源快照、目标及冲突处理记录。</param>
    /// <param name="partial">续传时的临时文件快照，首次写入时为空。</param>
    /// <param name="token">中断复制和校验的令牌。</param>
    /// <returns>目标文件已完成改名的任务。</returns>
    private async Task WriteAsync(string path, TransferFileState state, TransferStamp? partial, CancellationToken token)
    {
        var target = state.Path;
        var stamp = state.Stamp;
        var name = Path.GetFileName(target);
        if (await source.StatAsync(path, token) != stamp)
            throw new IOException(Translate("源文件已变化，请重试。", "Source changed. Retry the transfer.") + " " + name);
        var id = state.TemporaryId ?? state.ReservedId ?? Guid.NewGuid();
        var temp = destination.PartialPath(target, id);
        long offset = partial?.Length ?? 0;
        // 完整分片无需追加，改名前仍强制执行整文件校验，避免重复读取相同的全部字节。
        if (offset > 0 && (!recovering || offset < stamp.Length))
        {
            var original = await source.PrefixHashAsync(path, offset, buffer, options, token);
            var written = await destination.PrefixHashAsync(temp, offset, buffer, options, token);
            if (!original.AsSpan().SequenceEqual(written) || await source.StatAsync(path, token) != stamp)
                throw Changed(temp);
        }
        var output = partial == null ? await destination.OpenAsync(temp, true, token)
                                    : await destination.ContinueAsync(temp, partial, token);
        state.TemporaryId = id;
        try
        {
            byte[]? expected;
            await using (output)
            {
                token.ThrowIfCancellationRequested();
                if (partial == null)
                    destination.Protect(temp);
                await using var input = await source.OpenAsync(path, false, token);
                if (offset > 0 && input.Seek(offset, SeekOrigin.Begin) != offset)
                    throw Changed(path);
                expected = await StreamAsync(input, output, stamp.Length - offset, name, token);
            }
            var received = await destination.StatAsync(temp, token);
            if (await source.StatAsync(path, token) != stamp || received == null || received.Length != stamp.Length)
                throw new IOException(Translate("文件发生变化或写入不完整。", "File changed or incomplete write.") + " " + name);
            if (recovering)
                await VerifyContentAsync(path, temp, stamp, received, token);
            else if (expected != null)
            {
                await using var check = await destination.OpenAsync(temp, false, token);
                var actual = await StreamAsync(check, null, stamp.Length, name, token);
                if (!expected.AsSpan().SequenceEqual(actual))
                    throw new IOException(Translate("SHA256 校验失败。", "SHA256 mismatch.") + " " + name);
            }
            await ResumeAsync(token);
            await destination.CommitAsync(temp, target, state.Previous, token);
            state.TemporaryId = null;
            if (checkpoint != null && directories > 0)
                state.Committed = await destination.StatAsync(target, CancellationToken.None) ?? throw Changed(target);
        }
        catch (Exception transferError)
        {
            if (state.TemporaryId == null)
                throw;
            if (checkpoint != null && (transferError is TransferPausedException || options.PauseRequested?.Invoke() == true ||
                !token.IsCancellationRequested && transferError is not OperationCanceledException))
            {
                Report(name);
                throw;
            }
            try
            {
                await destination.CleanupAsync(temp);
                state.TemporaryId = null;
            }
            catch (Exception cleanupError)
            {
                throw new IOException(transferError.Message + " " +
                    Translate("无法确认已清理临时文件。", "Temporary file cleanup could not be confirmed.") + " " + temp,
                    new AggregateException(transferError, cleanupError));
            }
            throw;
        }
    }

    /// <summary>分块复制或回读，校验阶段复用缓冲区并遵守同一暂停和取消约定。</summary>
    /// <param name="input">源内容或待复核的临时文件。</param>
    /// <param name="output">写入流，只校验时为空。</param>
    /// <param name="size">预期长度，单位为字节。</param>
    /// <param name="name">当前文件名。</param>
    /// <param name="token">中断读写和暂停等待的令牌。</param>
    /// <returns>启用校验时返回 SHA256 摘要，否则返回空。</returns>
    private async Task<byte[]?> StreamAsync(Stream input, Stream? output, long size, string name, CancellationToken token)
    {
        using var hash = options.Verify && !recovering ? IncrementalHash.CreateHash(HashAlgorithmName.SHA256) : null;
        while (true)
        {
            await ResumeAsync(token);
            int count = await input.ReadAsync(buffer, token);
            if (count > size || count == 0 && size > 0)
                throw new IOException(Translate("文件长度已变化。", "File length changed.") + " " + name);
            if (count == 0)
                return hash?.GetHashAndReset();
            size -= count;
            hash?.AppendData(buffer, 0, count);
            if (output != null)
            {
                await output.WriteAsync(buffer.AsMemory(0, count), token);
                completed += count;
                if (progressClock.ElapsedMilliseconds >= 125)
                    Report(name);
            }
        }
    }

    /// <summary>只在文件、目录和块边界暂停，恢复后再次确认取消状态。</summary>
    /// <param name="token">可同时中断暂停等待的令牌。</param>
    /// <returns>允许继续操作时完成的任务。</returns>
    private async Task ResumeAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        await options.WaitWhilePaused(token);
        token.ThrowIfCancellationRequested();
    }

    /// <summary>报告累计字节并重置节流计时，避免频繁更新界面。</summary>
    /// <param name="name">当前文件或文件夹名称。</param>
    private void Report(string name)
    {
        var progress = new TransferProgress(completed, total, name);
        if (checkpoint != null)
            checkpoint.Progress = progress;
        options.Progress.Report(progress);
        progressClock.Restart();
    }
}
