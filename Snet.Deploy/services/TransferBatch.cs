using System.Diagnostics;
using System.Security.Cryptography;

namespace Snet.Deploy;

/// <summary>预检一个文件或目录树，逐个以临时文件传输并提交，失败时保留已成功提交的文件。</summary>
/// <param name="source">只读取内容的发送端。</param>
/// <param name="destination">创建临时文件并执行改名的接收端。</param>
/// <param name="options">来自当前队列项的界面交互约定。</param>
internal sealed class TransferBatch(TransferStore source, TransferStore destination, TransferOptions options)
{
    private readonly List<(string Source, string Path, TransferStamp Stamp, TransferStamp? Previous)> files = [];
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
        await destination.DirectoryAsync(folder, !destination.Local, token);
        await PlanAsync(path, folder, token);
        if (files.Count > 0)
            await destination.CheckSpaceAsync(folder, total, token);
        string name = Path.GetFileName(path);
        Report(name);
        foreach (var file in files)
        {
            await ResumeAsync(token);
            name = Path.GetFileName(file.Path);
            await WriteAsync(file.Source, file.Path, file.Stamp, file.Previous, token);
        }
        Report(name);
        var summary = directories == 0 && skipped > 0
            ? Translate("已跳过同名文件，保留原件。", "Skipped the existing file and kept the original.")
            : Translate($"完成 {files.Count} 个文件，{directories} 个文件夹，跳过 {skipped} 个文件。",
                $"Files completed: {files.Count}, folders: {directories}, skipped: {skipped}.");
        return new(files.Count, skipped, (directories == 0 ? name : Path.GetFileName(path)) + " · " + summary);
    }

    /// <summary>使用显式栈遍历本地树，先创建目录再安排文件，拒绝跟随链接。</summary>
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
                await destination.DirectoryAsync(target, true, token);
                directories++;
                foreach (string child in Directory.EnumerateFileSystemEntries(item.Path))
                {
                    await ResumeAsync(token);
                    pending.Push((child, target));
                }
                continue;
            }
            var stamp = await source.StatAsync(item.Path, token) ?? throw new FileNotFoundException(item.Path);
            var previous = await destination.StatAsync(target, token);
            if (previous != null)
            {
                switch (await options.ResolveConflict(target, token))
                {
                    case ConflictChoice.Skip:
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
            files.Add((item.Path, target, stamp, previous));
        }
        token.ThrowIfCancellationRequested();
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

    /// <summary>独占创建同目录临时文件，按需校验并提交，出错时只清理自己创建的临时文件。</summary>
    /// <param name="path">源文件路径。</param>
    /// <param name="target">文件提交时的最终路径。</param>
    /// <param name="stamp">来源预检结果。</param>
    /// <param name="previous">已确认覆盖的原文件信息，禁止覆盖时为空。</param>
    /// <param name="token">中断复制和校验的令牌。</param>
    /// <returns>目标文件已完成改名的任务。</returns>
    private async Task WriteAsync(string path, string target, TransferStamp stamp, TransferStamp? previous, CancellationToken token)
    {
        var name = Path.GetFileName(target);
        if (await source.StatAsync(path, token) != stamp)
            throw new IOException(Translate("源文件已变化，请重试。", "Source changed. Retry the transfer.") + " " + name);
        var parent = destination.Local ? Path.GetDirectoryName(target)! : RemotePath.Parent(target);
        var temp = destination.Child(parent, $".snet-{Guid.NewGuid():N}.part");
        var output = await destination.OpenAsync(temp, true, token);
        try
        {
            byte[]? expected;
            await using (output)
            {
                token.ThrowIfCancellationRequested();
                destination.Protect(temp);
                await using var input = await source.OpenAsync(path, false, token);
                expected = await StreamAsync(input, output, stamp.Length, name, token);
            }
            if (await source.StatAsync(path, token) != stamp || (await destination.StatAsync(temp, token))?.Length != stamp.Length)
                throw new IOException(Translate("文件发生变化或写入不完整。", "File changed or incomplete write.") + " " + name);
            if (expected != null)
            {
                await using var check = await destination.OpenAsync(temp, false, token);
                var actual = await StreamAsync(check, null, stamp.Length, name, token);
                if (!expected.AsSpan().SequenceEqual(actual))
                    throw new IOException(Translate("SHA256 校验失败。", "SHA256 mismatch.") + " " + name);
            }
            await ResumeAsync(token);
            await destination.CommitAsync(temp, target, previous, token);
        }
        catch (Exception transferError)
        {
            try { await destination.CleanupAsync(temp); }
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
        using var hash = options.Verify ? IncrementalHash.CreateHash(HashAlgorithmName.SHA256) : null;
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
        options.Progress.Report(new(completed, total, name));
        progressClock.Restart();
    }
}
