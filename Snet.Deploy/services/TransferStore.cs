using Renci.SshNet;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Snet.Deploy;

/// <summary>提供本机或 SFTP 端的文件操作，两种传输方向共用同一套临时文件与冲突处理逻辑。</summary>
/// <param name="client">由 Remote 持有的已验证连接，空值表示本机。</param>
/// <param name="session">在同一台 Ubuntu 主机就地计算断点摘要的命令通道。</param>
internal sealed class TransferStore(SftpClient? client = null, Remote? session = null)
{
    bool? supportsDigest;

    /// <summary>是否使用本机文件系统，仅本机来源允许递归枚举。</summary>
    public bool Local => client == null;

    /// <summary>限定为本机绝对路径，拒绝从 UNC、设备别名或备用数据流读写。</summary>
    /// <param name="path">用户选择的本机路径。</param>
    /// <returns>去除末尾分隔符后的本机路径。</returns>
    internal static string LocalPath(string path)
    {
        if (!SourceInfo.IsLocalPath(path) || path.AsSpan(2).Contains(':'))
            throw new InvalidDataException(Translate("请选择本机绝对路径。", "Select an absolute local path."));
        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
    }

    /// <summary>拼接一个目标名称，禁止跨目录写入、Windows 设备名与受保护的远程路径。</summary>
    /// <param name="folder">本次传输已验证的父目录。</param>
    /// <param name="name">不包含路径的单个名称。</param>
    /// <returns>本机或远端的目标绝对路径。</returns>
    public string Child(string folder, string name)
    {
        if (client != null)
        {
            var path = RemotePath.Child(folder, name);
            if (!RemotePath.CanModify(path))
                throw new InvalidDataException(Translate("不允许写入此路径。", "Cannot write to this path.") + " " + path);
            return path;
        }
        if (string.IsNullOrWhiteSpace(name) || name.EndsWith('.') || name.EndsWith(' ') ||
            name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
            Regex.IsMatch(name.Split('.')[0].TrimEnd(), @"^(?:CON|PRN|AUX|NUL|CONIN\$|CONOUT\$|(?:COM|LPT)[0-9¹²³])$",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
            throw new InvalidDataException(Translate("无效的本机文件名。", "Invalid local file name.") + " " + name);
        return Path.Combine(folder, name);
    }

    /// <summary>逐级检查本机路径，避免进入符号链接、目录联接与其他重解析点。</summary>
    /// <param name="path">已规范化的本机路径。</param>
    internal static void RejectLinks(string path)
    {
        for (string? current = path; current != null; current = Path.GetDirectoryName(current))
        {
            if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException(Translate("不能传输链接或重解析点。", "Links and reparse points cannot be transferred.") + " " + current);
        }
    }

    /// <summary>确认目标目录存在，允许上传时合并或逐级创建缺失目录。</summary>
    /// <param name="path">请求的目标目录。</param>
    /// <param name="create">是否允许创建缺失目录。</param>
    /// <param name="token">取消目录查询与创建的令牌。</param>
    /// <returns>可继续处理子项时完成的任务。</returns>
    public async Task DirectoryAsync(string path, bool create, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (client != null)
        {
            await RemotePath.EnsureDirectoryAsync(client, path, create, token);
            return;
        }
        if (create && !Directory.Exists(path))
        {
            RejectLinks(Path.GetDirectoryName(path)!);
            Directory.CreateDirectory(path);
        }
        RejectLinks(path);
        if (!Directory.Exists(path))
            throw new DirectoryNotFoundException(path);
    }

    /// <summary>检查接收端单个目录的剩余空间。</summary>
    /// <param name="folder">已验证的接收目录。</param>
    /// <param name="bytes">本批需要写入的字节数。</param>
    /// <param name="token">中断远端空间查询的令牌。</param>
    /// <returns>容量满足要求或无法获取容量时完成的任务。</returns>
    public async Task CheckSpaceAsync(string folder, long bytes, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (client == null)
            UploadSpace.Require(folder, bytes, new DriveInfo(Path.GetPathRoot(folder)!).AvailableFreeSpace);
        else
            await UploadSpace.CheckAsync(new Dictionary<string, long> { [folder] = bytes }, client, session, token);
    }

    /// <summary>按实际目标目录所在文件系统分别核对上传清单。</summary>
    /// <param name="folders">每个实际接收目录尚需写入的字节数。</param>
    /// <param name="token">取消容量检查的令牌。</param>
    /// <returns>所有目标均能确认可用容量时为真。</returns>
    internal Task<bool> CheckUploadSpaceAsync(Dictionary<string, long> folders, CancellationToken token) =>
        UploadSpace.CheckAsync(folders, client!, session, token);

    /// <summary>检查自动改名的候选是否已被文件或目录占用。</summary>
    /// <param name="path">待尝试的完整路径。</param>
    /// <param name="token">取消远端查询的令牌。</param>
    /// <returns>候选路径已被占用时为真。</returns>
    public Task<bool> ExistsAsync(string path, CancellationToken token) =>
        client == null ? Task.FromResult(Path.Exists(path)) : client.ExistsAsync(path, token);

    /// <summary>获取普通文件的长度和最后修改时间，拒绝把目录、链接和设备当成文件。</summary>
    /// <param name="path">待检查的文件路径。</param>
    /// <param name="token">中断文件检查的令牌。</param>
    /// <returns>文件元数据，不存在时为空。</returns>
    public async Task<TransferStamp?> StatAsync(string path, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (client == null)
        {
            try
            {
                RejectLinks(path);
                var info = new FileInfo(path);
                if ((info.Attributes & FileAttributes.Directory) == 0)
                    return new(info.Length, info.LastWriteTimeUtc);
            }
            catch (FileNotFoundException) { return null; }
        }
        else
        {
            var file = await RemotePath.TryGetAsync(client, path, token);
            if (file == null)
                return null;
            if (file.IsRegularFile && file.Length >= 0)
            {
                static int Bits(bool read, bool write, bool execute) => (read ? 4 : 0) + (write ? 2 : 0) + (execute ? 1 : 0);
                var mode = Bits(file.OwnerCanRead, file.OwnerCanWrite, file.OwnerCanExecute) * 100 +
                    Bits(file.GroupCanRead, file.GroupCanWrite, file.GroupCanExecute) * 10 +
                    Bits(file.OthersCanRead, file.OthersCanWrite, file.OthersCanExecute);
                return new(file.Length, file.LastWriteTimeUtc, (short)mode);
            }
        }
        throw new InvalidDataException(Translate("此路径不是普通文件。", "Expected a regular file.") + " " + path);
    }

    /// <summary>打开只读文件或独占创建临时文件，绝不截断既有文件。</summary>
    /// <param name="path">读入的源文件或新建的临时路径。</param>
    /// <param name="create">为真时独占新建并写入，为假时只读。</param>
    /// <param name="token">中断读取打开操作的令牌。</param>
    /// <returns>由传输器释放的异步文件流。</returns>
    public async Task<Stream> OpenAsync(string path, bool create, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var mode = create ? FileMode.CreateNew : FileMode.Open;
        var access = create ? FileAccess.Write : FileAccess.Read;
        if (client == null)
        {
            RejectLinks(create ? Path.GetDirectoryName(path)! : path);
            return new FileStream(path, mode, access, create ? FileShare.None : FileShare.Read, 4096, FileOptions.Asynchronous | FileOptions.SequentialScan);
        }
        if (create)
        {
            // 预检与写入之间可能等待过冲突确认，不能直接信任当时的父目录。
            await RemotePath.EnsureDirectoryAsync(client, RemotePath.Parent(path), false, token);
            token.ThrowIfCancellationRequested();
        }
        // 等待独占创建的明确答复，再交给上层负责清理，避免误删并非自己创建的文件。
        return await client.OpenAsync(path, mode, access, create ? CancellationToken.None : token);
    }

    /// <summary>远端临时内容先限制为所有者读写，避免写入尚未完成时被其他用户读取。</summary>
    /// <param name="path">刚刚独占创建的空临时文件。</param>
    public void Protect(string path) => client?.ChangePermissions(path, 600);

    /// <summary>从程序生成的随机标识还原同目录分片路径，不接受外部传入的临时文件名。</summary>
    /// <param name="target">本次预检确认的最终文件路径。</param>
    /// <param name="id">创建分片时的随机标识。</param>
    /// <returns>与原目标同级的临时文件路径。</returns>
    internal string PartialPath(string target, Guid id) =>
        Child(Local ? Path.GetDirectoryName(target)! : RemotePath.Parent(target), $".snet-{id:N}.part");

    /// <summary>不截断地重新打开已验证的分片，只有实际长度仍与校验值一致时才允许追加。</summary>
    /// <param name="path">断点记录对应的分片路径。</param>
    /// <param name="stamp">校验前读取的分片状态。</param>
    /// <param name="token">取消重新打开操作的令牌。</param>
    /// <returns>已定位到分片末尾的可写流。</returns>
    internal async Task<Stream> ContinueAsync(string path, TransferStamp stamp, CancellationToken token)
    {
        if (await StatAsync(path, token) != stamp)
            throw new IOException(Translate("续传分片已变化。", "The partial file has changed."));
        Stream output = client == null
            ? new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.None, 4096, FileOptions.Asynchronous)
            : await client.OpenAsync(path, FileMode.Open, FileAccess.Write, token);
        try
        {
            if (output.Length != stamp.Length || output.Seek(stamp.Length, SeekOrigin.Begin) != stamp.Length)
                throw new IOException(Translate("无法定位到续传位置。", "Cannot seek to the saved offset."));
            return output;
        }
        catch
        {
            await output.DisposeAsync();
            throw;
        }
    }

    /// <summary>核对已传前缀。Ubuntu 优先就地计算 SHA256，只有纯 SFTP 环境才回读前缀。</summary>
    /// <param name="path">已验证的普通文件路径。</param>
    /// <param name="length">待校验的字节数。</param>
    /// <param name="buffer">当前批次独占的流式复制缓冲区，避免为每个文件重复分配大数组。</param>
    /// <param name="options">暂停回调及传输设置。</param>
    /// <param name="token">中断摘要计算的令牌。</param>
    /// <returns>文件指定前缀的 SHA256 摘要。</returns>
    internal async Task<byte[]> PrefixHashAsync(string path, long length, byte[] buffer, TransferOptions options, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        await options.WaitWhilePaused(token);
        if (session != null && supportsDigest != false)
        {
            var encoded = Convert.ToBase64String(Encoding.UTF8.GetBytes(RemotePath.Normalize(path)));
            var command = Remote.Script("file-prefix", FormattableString.Invariant($"encoded_path='{encoded}'\nlength={length}\n"));
            try
            {
                // 仅支持 SFTP 的服务可能拒绝执行命令但不关闭通道，限制首次等待时间。
                using var check = CancellationTokenSource.CreateLinkedTokenSource(token, options.PauseToken);
                bool small = length <= 64L << 20;
                var canExecute = small || supportsDigest == true || (await session.RunAsync("command -v python3", check.Token, 4)).Length > 0;
                var result = canExecute ? await session.RunAsync(command, check.Token, small ? 5 : 900) : "";
                if (result.Length == 64 && result.All(char.IsAsciiHexDigit))
                {
                    supportsDigest = true;
                    return Convert.FromHexString(result);
                }
            }
            catch (Exception) when (options.PauseToken.IsCancellationRequested) { throw new TransferPausedException(); }
            catch (Exception) when (!token.IsCancellationRequested && client?.IsConnected == true)
            {
                // 仅开放 SFTP 或未安装 Python 的账户仍须完成全量前缀比对。
            }
            supportsDigest = false;
        }
        await using var stream = await OpenAsync(path, false, token);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        while (length > 0)
        {
            await options.WaitWhilePaused(token);
            var count = await stream.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, length)), token);
            if (count == 0)
                throw new EndOfStreamException(Translate("续传校验时文件长度已变化。", "File length changed during resume verification."));
            hash.AppendData(buffer, 0, count);
            length -= count;
        }
        return hash.GetHashAndReset();
    }

    /// <summary>仅在用户选择覆盖且目标未发生可检测变化时原子替换，其余使用禁止覆盖的改名操作。</summary>
    /// <param name="temp">已关闭并校验的临时文件。</param>
    /// <param name="path">最终目标文件路径。</param>
    /// <param name="previous">确认覆盖时的原文件信息，空值表示不允许覆盖。</param>
    /// <param name="token">开始最终改名前允许取消。</param>
    /// <returns>原子改名完成后的任务。</returns>
    public async Task CommitAsync(string temp, string path, TransferStamp? previous, CancellationToken token)
    {
        if (await StatAsync(path, token) != previous)
            throw new IOException(Translate("目标已变化，请重试。", "Destination changed. Retry the transfer.") + " " + path);
        token.ThrowIfCancellationRequested();
        if (client == null)
            File.Move(temp, path, previous != null);
        else if (previous == null)
            await client.RenameFileAsync(temp, path, CancellationToken.None);
        else
        {
            // SSH.NET 仅同步重载支持 POSIX 原子覆盖，不支持时保留原件并报告失败。
            client.ChangePermissions(temp, previous.Mode);
            token.ThrowIfCancellationRequested();
            client.RenameFile(temp, path, isPosix: true);
        }
    }

    /// <summary>传输中断后单独清理本次独占创建的临时文件，不继承已取消的操作令牌。</summary>
    /// <param name="temp">本次写入的临时文件绝对路径。</param>
    /// <returns>删除操作完成的任务。</returns>
    public async Task CleanupAsync(string temp)
    {
        if (client == null)
            File.Delete(temp);
        else
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            if (await RemotePath.TryGetAsync(client, temp, deadline.Token) is { IsRegularFile: true })
                await client.DeleteFileAsync(temp, deadline.Token);
        }
    }
}
