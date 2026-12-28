using System.Globalization;
using Renci.SshNet;

namespace Snet.Deploy;

/// <summary>按实际接收文件系统预检一个上传项，避免用浏览中的目录或根分区代替真实写入位置。</summary>
internal static class UploadSpace
{
    /// <summary>按已验证的目标父目录累计未写入的字节，覆盖时仍需同目录临时文件的空间。</summary>
    /// <param name="files">完成重名处理和断点核对的传输计划。</param>
    /// <param name="token">取消大目录清单统计的令牌。</param>
    /// <returns>每个接收目录剩余写入量，已提交或跳过的文件不再计入。</returns>
    internal static Dictionary<string, long> Plan(
        IEnumerable<(string Source, TransferFileState State, TransferStamp? Partial)> files, CancellationToken token)
    {
        var folders = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var (_, state, partial) in files)
        {
            token.ThrowIfCancellationRequested();
            if (state.Committed != null || state.Skipped)
                continue;
            var folder = state.Path[..Math.Max(1, state.Path.LastIndexOf('/'))];
            var bytes = state.Stamp.Length - (partial?.Length ?? 0);
            folders[folder] = checked(folders.GetValueOrDefault(folder) + bytes);
        }
        return folders;
    }

    /// <summary>优先使用当前 SFTP 会话，服务器不支持 statvfs 时尝试 Ubuntu 的 stat 命令。</summary>
    /// <param name="folders">各目标目录本次需要的字节数。</param>
    /// <param name="client">当前上传使用的 SFTP 客户端。</param>
    /// <param name="session">同一已验证主机上的可选命令会话。</param>
    /// <param name="token">取消或暂停预检的令牌。</param>
    /// <returns>是否所有目录均能取得容量。</returns>
    internal static Task<bool> CheckAsync(Dictionary<string, long> folders, SftpClient client, Remote? session, CancellationToken token)
    {
        bool shellAvailable = session != null;
        return CheckAsync(folders, async (folder, cancel) =>
        {
            var status = await RemotePath.FileSystemAsync(client, folder, cancel);
            if (status != null || !shellAvailable)
                return status;
            try
            {
                var path = RemotePath.Normalize(folder).Replace("'", "'\\''");
                var output = await session!.RunAsync($"LC_ALL=C stat -f -c '%i %S %a' -- '{path}'", cancel, 4);
                return Parse(output);
            }
            catch (Exception) when (!cancel.IsCancellationRequested && client.IsConnected)
            {
                // 仅开放 SFTP 的主机不反复尝试命令通道，保留原有文件上传兼容性。
                shellAvailable = false;
                return null;
            }
        }, token);
    }

    /// <summary>解析 GNU stat 返回的十六进制文件系统标识、基本块大小和非特权账户可用块数。</summary>
    /// <param name="output">命令输出的一行无本地化数字。</param>
    /// <returns>校验通过的容量，未知或超出可表达范围时为空。</returns>
    internal static (ulong Id, long Free, bool ReadOnly)? Parse(string output)
    {
        if (output.Split(' ', StringSplitOptions.RemoveEmptyEntries) is not [var id, var size, var count] ||
            !ulong.TryParse(id, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var volume) ||
            !long.TryParse(size, NumberStyles.None, CultureInfo.InvariantCulture, out var block) || block <= 0 ||
            !long.TryParse(count, NumberStyles.None, CultureInfo.InvariantCulture, out var blocks) || blocks > long.MaxValue / block)
            return null;
        return (volume, block * blocks, false);
    }

    /// <summary>一个目录只读一次，同一文件系统下的多个目录共享可用空间，取各次查询中较小的容量。</summary>
    /// <param name="folders">已按父目录汇总的待写入字节数。</param>
    /// <param name="query">按目录读取文件系统标识、可用容量和只读状态。</param>
    /// <param name="token">取消容量校验的令牌。</param>
    /// <returns>全部容量已知时为真。已知空间不足或目标只读时抛出异常。</returns>
    internal static async Task<bool> CheckAsync(Dictionary<string, long> folders,
        Func<string, CancellationToken, Task<(ulong Id, long Free, bool ReadOnly)?>> query, CancellationToken token)
    {
        bool known = true;
        var volumes = new Dictionary<ulong, (long Required, long Free)>();
        foreach (var (path, bytes) in folders)
        {
            token.ThrowIfCancellationRequested();
            var status = await query(path, token);
            token.ThrowIfCancellationRequested();
            if (status is not { } volume)
            {
                known = false;
                continue;
            }
            if (volume.ReadOnly)
                throw new IOException(Translate($"目标分区为只读，无法上传到 {path}。", $"Read-only file system. Cannot upload to {path}."));
            var required = bytes;
            var free = volume.Free;
            if (volumes.TryGetValue(volume.Id, out var previous))
            {
                required = checked(previous.Required + bytes);
                free = Math.Min(previous.Free, free);
            }
            Require(path, required, free);
            volumes[volume.Id] = (required, free);
        }
        return known;
    }

    /// <summary>指出容量不足的实际目标目录，以及该文件系统还需写入和当前可用的字节数。</summary>
    /// <param name="path">本次预检的接收目录。</param>
    /// <param name="required">同一分区仍需写入的字节数。</param>
    /// <param name="free">该分区的可用字节数。</param>
    internal static void Require(string path, long required, long free)
    {
        if (required <= free)
            return;
        var need = FileBrowserViewModel.SizeText(required);
        var available = FileBrowserViewModel.SizeText(free);
        var missing = FileBrowserViewModel.SizeText(required - free);
        throw new IOException(Translate($"目标分区空间不足 · {path} · 需要 {need}，可用 {available}，还差 {missing}。",
            $"Insufficient space at {path}. Need {need}, {available} available, short by {missing}."));
    }
}
