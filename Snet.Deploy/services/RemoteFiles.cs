using System.Text;
using Renci.SshNet;
using Renci.SshNet.Common;
using Renci.SshNet.Sftp;

namespace Snet.Deploy;

/// <summary>单台已验证服务器的文件浏览会话，默认使用部署账户权限，仅在明确授权后可辅助创建指定部署目录。</summary>
internal sealed class RemoteFiles : IDisposable, IAsyncDisposable
{
    readonly Target target;
    readonly object gate = new();
    Remote? remote;
    SftpClient? client;
    string home = "";
    bool disposed;

    /// <summary>检查用户批准、连接状态与固定指纹，并固定此次操作的目标副本。</summary>
    /// <param name="target">已通过工作台 SSH 连接测试的服务器。</param>
    public RemoteFiles(Target target)
    {
        target.RequireVerifiedConnection();
        this.target = target with { };
    }

    /// <summary>当前的文件浏览连接是否仍可用。</summary>
    public bool IsConnected => client?.IsConnected == true;

    /// <summary>打开文件页时只读查询上次异常退出的单文件长度。目录树等用户点继续再统一预检。</summary>
    /// <param name="item">与本次已验证服务器匹配的中断记录。</param>
    /// <param name="token">目录浏览取消令牌。</param>
    /// <returns>接收端当前长度对应的暂估进度，无法推断时为空。</returns>
    internal async Task<TransferProgress?> MeasureAsync(TransferCheckpoint item, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (item.Folder || !item.InFlight || !item.Files.TryGetValue(item.Source, out var file) ||
            file.Skipped || (file.TemporaryId ?? file.ReservedId) is not { } id)
            return null;
        // 本机分片需要同步查询文件属性，SFTP 查询也可能同步完成，不占用调度器。
        await Task.CompletedTask.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
        token.ThrowIfCancellationRequested();
        var receiver = item.Download ? new TransferStore() : new TransferStore(Client);
        if (receiver.Child(item.Destination, Path.GetFileName(file.Path)) != file.Path)
            return null;
        var temp = receiver.PartialPath(file.Path, id);
        var actual = await receiver.StatAsync(temp, token).ConfigureAwait(false);
        return actual != null && actual.Length <= file.Stamp.Length
            ? new TransferProgress(actual.Length, file.Stamp.Length, Path.GetFileName(file.Path)) : null;
    }

    /// <summary>获取已打开的 SFTP 连接，禁止在读取目录时隐式重连。</summary>
    SftpClient Client => client is { IsConnected: true } active ? active :
        throw new IOException(Translate("文件连接已断开，请重新测试 SSH。", "File connection lost. Test SSH again."));

    /// <summary>打开当前服务器独享的 SFTP 通道，并读取实际登录目录。</summary>
    /// <param name="token">切换服务器或离开文件页时的取消令牌。</param>
    /// <returns>服务器返回的规范化主目录路径。</returns>
    public async Task<string> OpenAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (IsConnected)
                return home;
        }

        var session = new Remote(target);
        try
        {
            var ftp = await session.OpenSftpAsync(token).ConfigureAwait(false);
            string directory = RemotePath.Normalize(ftp.WorkingDirectory);
            lock (gate)
            {
                ObjectDisposedException.ThrowIf(disposed, this);
                token.ThrowIfCancellationRequested();
                if (remote != null)
                    throw new InvalidOperationException(Translate("请重新打开「磁盘」页。", "Reopen the Disks tab."));
                client = ftp;
                home = directory;
                remote = session;
                return home;
            }
        }
        catch
        {
            await session.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>使用目录项中的属性批量构造列表，包含隐藏文件，不解析链接目标。</summary>
    /// <param name="path">目标绝对目录。</param>
    /// <param name="token">切换目录或取消读取的令牌。</param>
    /// <returns>目录优先并按名称排序的条目及可用空间。</returns>
    public async Task<RemoteListing> ListAsync(string path, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        // 复用空闲连接时 SSH.NET 可能直接返回已接收的数据，确保枚举、权限转换与排序始终在后台。
        await Task.CompletedTask.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
        token.ThrowIfCancellationRequested();
        var ftp = Client;
        path = RemotePath.Normalize(path);
        await RemotePath.EnsureDirectoryAsync(ftp, path, false, token).ConfigureAwait(false);
        string prefix = path == "/" ? "/" : path + "/";
        var entries = new List<RemoteEntry>();
        await foreach (var file in ftp.ListDirectoryAsync(path, token).ConfigureAwait(false))
        {
            token.ThrowIfCancellationRequested();
            if (file.Name is "." or "..")
                continue;
            var item = RemotePath.ListedPath(prefix, file.Name, file.FullName);
            entries.Add(new RemoteEntry(file.Name, item, file.IsDirectory && !file.IsSymbolicLink,
                file.IsSymbolicLink, file.Length, file.LastWriteTimeUtc.ToLocalTime(), Permissions(file),
                $"{file.UserId}:{file.GroupId}") { IsRegularFile = file.IsRegularFile });
        }
        var free = await RemotePath.FreeBytesAsync(ftp, path, token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        // 原地排序避免在大目录上分配每列的排序键和索引数组。
        entries.Sort(CompareEntries);
        token.ThrowIfCancellationRequested();
        return new RemoteListing(path, entries.ToArray(), free);
    }

    /// <summary>目录排在前面，名称忽略大小写比较，大小写不同的同名条目按原文稳定排序。</summary>
    /// <param name="left">待比较的前一项。</param>
    /// <param name="right">待比较的后一项。</param>
    /// <returns>负数表示前一项应排在前面。</returns>
    internal static int CompareEntries(RemoteEntry left, RemoteEntry right)
    {
        if (left.IsDirectory != right.IsDirectory)
            return left.IsDirectory ? -1 : 1;
        var order = StringComparer.OrdinalIgnoreCase.Compare(left.Name, right.Name);
        return order != 0 ? order : string.CompareOrdinal(left.Name, right.Name);
    }

    /// <summary>删除确认前只读到首个有效目录项，包括隐藏条目，不构造完整目录或查询容量。</summary>
    /// <param name="path">准备删除的真实目录。</param>
    /// <param name="token">中断目录验证和枚举的令牌。</param>
    /// <returns>发现除当前和上级目录外的条目时为真。</returns>
    public async Task<bool> HasEntriesAsync(string path, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        await Task.CompletedTask.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
        var ftp = Client;
        path = RemotePath.Normalize(path);
        await RemotePath.EnsureDirectoryAsync(ftp, path, false, token).ConfigureAwait(false);
        await foreach (var file in ftp.ListDirectoryAsync(path, token).ConfigureAwait(false))
        {
            token.ThrowIfCancellationRequested();
            if (file.Name is not ("." or ".."))
                return true;
        }
        return false;
    }

    /// <summary>从已读取的权限位生成标准 Unix 文本，保留特殊执行位。</summary>
    /// <param name="file">目录枚举返回的单项属性。</param>
    /// <returns>包含读、写、执行和特殊权限的九个字符。</returns>
    static string Permissions(ISftpFile file)
    {
        var flags = file.Attributes;
        return new string([
            file.OwnerCanRead ? 'r' : '-', file.OwnerCanWrite ? 'w' : '-',
            ExecuteFlag(file.OwnerCanExecute, flags.IsUIDBitSet, 's'),
            file.GroupCanRead ? 'r' : '-', file.GroupCanWrite ? 'w' : '-',
            ExecuteFlag(file.GroupCanExecute, flags.IsGroupIDBitSet, 's'),
            file.OthersCanRead ? 'r' : '-', file.OthersCanWrite ? 'w' : '-',
            ExecuteFlag(file.OthersCanExecute, flags.IsStickyBitSet, 't')
        ]);
    }

    /// <summary>按 Unix 约定区分可执行、不可执行和特殊权限。</summary>
    /// <param name="executable">是否具有执行权限。</param>
    /// <param name="special">特殊位是否开启。</param>
    /// <param name="symbol">该特殊位的符号。</param>
    /// <returns>此用户类别的执行位字符。</returns>
    static char ExecuteFlag(bool executable, bool special, char symbol) =>
        special ? executable ? symbol : char.ToUpperInvariant(symbol) : executable ? 'x' : '-';

    /// <summary>限制写操作的目标，额外保护服务器返回的非标准主目录及其上级。</summary>
    /// <param name="path">即将修改的条目路径。</param>
    /// <returns>可交由服务器检查实际写权限的绝对路径。</returns>
    string WritablePath(string path)
    {
        path = RemotePath.Normalize(path);
        if (!RemotePath.CanModify(path) || path == home || home.StartsWith(path + "/", StringComparison.Ordinal))
            throw new InvalidDataException(Translate("不允许修改系统目录或登录主目录。", "System and login directories are protected."));
        return path;
    }

    /// <summary>只允许操作未发生符号链接跳转的普通文件和真实目录。</summary>
    /// <param name="path">通过保护检查的条目路径。</param>
    /// <param name="token">用于取消读取的令牌。</param>
    /// <returns>当前仍存在的文件或目录属性。</returns>
    async Task<ISftpFile> ExistingAsync(string path, CancellationToken token)
    {
        var file = await RemotePath.TryGetAsync(Client, path, token).ConfigureAwait(false);
        if (file == null || !(file.IsRegularFile || file.IsDirectory))
            throw new IOException(Translate("文件已不存在或类型不受支持。", "File missing or unsupported file type."));
        return file;
    }

    /// <summary>先通过 SFTP 独占创建目录，仅在创建权限被拒绝时提供一次明确的 sudo 确认。</summary>
    /// <param name="path">新目录的完整路径。</param>
    /// <param name="token">用于取消检查和创建的令牌。</param>
    /// <param name="confirmAdmin">提示具体主机与目录并请求授权，未提供回调时仅使用普通权限。</param>
    /// <returns>已创建返回真，用户取消授权返回假。</returns>
    public async Task<bool> CreateAsync(string path, CancellationToken token, Func<Task<bool>>? confirmAdmin = null)
    {
        path = WritablePath(path);
        var ftp = Client;
        var parent = RemotePath.Parent(path);
        var denied = Translate($"{target.User} 无权在 {parent} 新建文件夹，请选择可写目录或联系管理员。",
            $"{target.User} cannot create folders in {parent}. Choose a writable location or contact your administrator.");
        try
        {
            await RemotePath.EnsureDirectoryAsync(ftp, parent, false, token);
            if (await RemotePath.TryGetAsync(ftp, path, token) != null)
                throw new IOException(Translate("同名文件或文件夹已存在。", "A file or folder with this name already exists."));
        }
        catch (SftpPermissionDeniedException ex)
        {
            throw new UnauthorizedAccessException(denied, ex);
        }

        try
        {
            await ftp.CreateDirectoryAsync(path, token);
            return true;
        }
        catch (SftpPermissionDeniedException ex)
        {
            token.ThrowIfCancellationRequested();
            if (confirmAdmin == null || !CanAssistCreation(path))
                throw new UnauthorizedAccessException(denied, ex);
            if (!await confirmAdmin())
                return false;
        }

        token.ThrowIfCancellationRequested();
        try
        {
            var session = remote ?? throw new ObjectDisposedException(nameof(RemoteFiles));
            var response = await session.RunAsync(CreateCommand(path, session), token, admin: true).ConfigureAwait(false);
            if (response != "SNET_DIRECTORY_CREATED" ||
                await RemotePath.TryGetAsync(ftp, path, token).ConfigureAwait(false) is not { IsDirectory: true })
                throw new IOException(Translate("未能确认新目录，请刷新后检查。", "Could not verify the new folder. Refresh to check."));
            return true;
        }
        catch (Exception ex) when (!token.IsCancellationRequested)
        {
            throw new IOException(Translate($"无法确认创建 {path}。请检查 sudo 授权、密码和父目录权限。",
                $"Could not confirm creation of {path}. Check sudo authorization, password and parent permissions.") + " " + ex.Message, ex);
        }
    }

    /// <summary>仅允许在标准部署位置的包目录或其父目录内辅助创建，其他路径继续使用 SFTP。</summary>
    /// <param name="path">准备创建的完整目录路径。</param>
    /// <returns>允许询问用户是否使用一次 sudo 时返回真。</returns>
    internal bool CanAssistCreation(string path)
    {
        if (!RemotePath.CanModify(path) || !RemotePath.CanModify(target.Folder))
            return false;
        var parent = RemotePath.Parent(path);
        var folder = RemotePath.Normalize(target.Folder);
        return (folder.StartsWith("/opt/", StringComparison.Ordinal) || folder.StartsWith("/srv/", StringComparison.Ordinal) ||
            folder.StartsWith("/var/www/", StringComparison.Ordinal)) &&
            (parent == folder || parent == RemotePath.Parent(folder));
    }

    /// <summary>固定登录账户，将目录作为 Base64 数据传入脚本。凭据只通过 SSH 标准输入传递。</summary>
    /// <param name="path">用户本次明确授权的目录。</param>
    /// <param name="session">已核验的同主机 SSH 会话。</param>
    /// <returns>仅能新建一级目录的脚本命令。</returns>
    internal string CreateCommand(string path, Remote session)
    {
        path = WritablePath(path);
        if (!CanAssistCreation(path))
            throw new InvalidDataException(Translate("该路径不支持 sudo 创建。", "This path does not allow sudo creation."));
        var encoded = Convert.ToBase64String(Encoding.UTF8.GetBytes(path));
        return Remote.Script("file-create", session.AdminPrefix(true) + $"deploy_user='{target.User}'\nencoded_path='{encoded}'\n");
    }

    /// <summary>以登录用户身份在 Ubuntu 上解压到同级新目录，不传回压缩包内容。</summary>
    /// <param name="path">当前目录中的压缩包。</param>
    /// <param name="destination">用户确认的解压目录。</param>
    /// <param name="token">服务器操作的取消令牌。</param>
    /// <returns>脚本完成且 SFTP 确认目标目录后结束。</returns>
    public async Task ExtractAsync(string path, string destination, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var command = RemoteArchive.Command(WritablePath(path), WritablePath(destination));
        if (!(await ExistingAsync(path, token).ConfigureAwait(false)).IsRegularFile)
            throw new IOException(Translate("请选择普通压缩文件。", "Choose a regular archive file."));
        if (await RemotePath.TryGetAsync(Client, destination, token).ConfigureAwait(false) != null)
            RemoteArchive.CheckResult("SNET_EXISTS");
        var session = remote ?? throw new ObjectDisposedException(nameof(RemoteFiles));
        RemoteArchive.CheckResult(await session.RunAsync(command, token, 1800).ConfigureAwait(false));
        await RemotePath.EnsureDirectoryAsync(Client, destination, false, token).ConfigureAwait(false);
    }

    /// <summary>在同一目录中重命名文件或文件夹，拒绝覆盖任何已有条目。</summary>
    /// <param name="path">原始绝对路径。</param>
    /// <param name="destination">同目录下新名称的绝对路径。</param>
    /// <param name="token">用于取消检查与重命名的令牌。</param>
    /// <returns>重命名完成的任务。</returns>
    public async Task RenameAsync(string path, string destination, CancellationToken token)
    {
        path = WritablePath(path);
        destination = WritablePath(destination);
        if (RemotePath.Parent(path) != RemotePath.Parent(destination))
            throw new InvalidDataException(Translate("只允许在原目录内重命名。", "Rename within the same folder only."));
        await ExistingAsync(path, token).ConfigureAwait(false);
        var ftp = Client;
        if (await RemotePath.TryGetAsync(ftp, destination, token).ConfigureAwait(false) != null)
            throw new IOException(Translate("同名文件或文件夹已存在。", "A file or folder with this name already exists."));
        await ftp.RenameFileAsync(path, destination, token).ConfigureAwait(false);
    }

    /// <summary>通过固定脚本按真实目录句柄删除已确认的条目，普通删除不清空非空目录。</summary>
    /// <param name="path">用户在文件页确认的完整路径。</param>
    /// <param name="recursive">用户是否已明确确认同时删除全部子项。</param>
    /// <param name="token">取消查询或远端命令的令牌。</param>
    /// <returns>远端删除完成的任务。</returns>
    public async Task DeleteAsync(string path, bool recursive, CancellationToken token)
    {
        path = WritablePath(path);
        var item = await ExistingAsync(path, token).ConfigureAwait(false);
        await using var command = new Remote(target);
        string result = await command.RunAsync(DeleteCommand(path, item.IsDirectory, recursive), token, 120).ConfigureAwait(false);
        if (result == "SNET_DIRECTORY_NOT_EMPTY")
            throw new IOException(Translate("该目录已有内容，已取消删除。请刷新并重新确认。", "The folder is no longer empty. Refresh and confirm deletion again."));
    }

    /// <summary>仅向内嵌脚本传递 Base64 路径和固定类型标志，原始路径不参与命令解析。</summary>
    /// <param name="path">通过保护检查的删除路径。</param>
    /// <param name="directory">操作时重新读取的目标是否为目录。</param>
    /// <param name="recursive">是否允许删除整个目录树。</param>
    /// <returns>无需管理员权限的删除命令。</returns>
    internal static string DeleteCommand(string path, bool directory, bool recursive)
    {
        if (!RemotePath.CanModify(path))
            throw new InvalidDataException(Translate("禁止删除受保护的路径。", "Protected paths cannot be deleted."));
        string encoded = Convert.ToBase64String(Encoding.UTF8.GetBytes(RemotePath.Normalize(path)));
        return Remote.Script("file-delete", $"encoded_path='{encoded}'\nexpected_type={(directory ? "folder" : "file")}\nrecursive={(recursive ? 1 : 0)}\n");
    }

    /// <summary>关闭文件通道，释放同一会话关联的凭据和密钥资源。</summary>
    public void Dispose()
    {
        Remote? session;
        lock (gate)
        {
            disposed = true;
            session = remote;
            client = null;
            remote = null;
        }
        session?.Dispose();
    }

    /// <summary>将 SSH.NET 的同步断开与资源释放移出界面线程。</summary>
    /// <returns>会话完全关闭的异步任务。</returns>
    public ValueTask DisposeAsync() => new(Task.Run(Dispose));
}
