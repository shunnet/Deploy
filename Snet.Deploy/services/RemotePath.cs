using System.Text;
using Renci.SshNet;
using Renci.SshNet.Common;
using Renci.SshNet.Sftp;

namespace Snet.Deploy;

/// <summary>统一浏览和传输使用的 Ubuntu 路径规则，避免使用 Windows 路径语义。</summary>
internal static class RemotePath
{
    /// <summary>规范化绝对路径，折叠多余斜线，拒绝相对跳转、控制符和编码不明确的名称。</summary>
    /// <param name="path">用户输入或服务器返回的绝对路径。</param>
    /// <returns>以单斜线起始且除根目录外不以斜线结尾的路径。</returns>
    public static string Normalize(string path)
    {
        if (string.IsNullOrEmpty(path) || path[0] != '/')
            throw new InvalidDataException(Translate("请输入以 / 开头的 Ubuntu 绝对路径。", "Enter an absolute Ubuntu path starting with /."));
        var parts = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        foreach (var name in parts)
            ValidateName(name);
        return CheckLength("/" + string.Join('/', parts));
    }

    /// <summary>验证名称只占用一级，且可以原样往返于 SFTP 和界面。</summary>
    /// <param name="name">单个文件或目录名称，保留合法空格。</param>
    static void ValidateName(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name is "." or ".." || Encoding.UTF8.GetByteCount(name) > 255)
            throw new InvalidDataException(Translate("请填写有效名称，UTF-8 编码后不得超过 255 字节。",
                "Enter a valid name of up to 255 UTF-8 bytes."));
        foreach (var symbol in name.EnumerateRunes())
            if (symbol.Value is '/' or '\\' || symbol == Rune.ReplacementChar || Rune.IsControl(symbol))
                throw new InvalidDataException(Translate("名称不能包含路径分隔符、无效字符或控制字符。",
                    "Names cannot contain path separators, invalid characters or control characters."));
    }

    /// <summary>限制发送至 Ubuntu 的路径长度，为结尾空字符留出一个字节。</summary>
    /// <param name="path">已验证各级名称的绝对路径。</param>
    /// <returns>未超出系统路径长度的原路径。</returns>
    static string CheckLength(string path)
    {
        if (Encoding.UTF8.GetByteCount(path) >= 4096)
            throw new InvalidDataException(Translate("Ubuntu 路径过长。", "The Ubuntu path is too long."));
        return path;
    }

    /// <summary>只接受当前目录中的单个子项，不允许替换父路径。</summary>
    /// <param name="folder">父目录的绝对路径。</param>
    /// <param name="name">子项名称。</param>
    /// <returns>验证后的完整子路径。</returns>
    public static string Child(string folder, string name)
    {
        ValidateName(name);
        return CheckLength(Normalize(folder).TrimEnd('/') + "/" + name);
    }

    /// <summary>核对 SFTP 返回的完整路径，在大目录中避免为每个子项重复解析父目录。</summary>
    /// <param name="prefix">已经规范化且以单个斜线结尾的目录前缀。</param>
    /// <param name="name">目录项的单个名称。</param>
    /// <param name="fullPath">SFTP 提供的完整路径。</param>
    /// <returns>属于所请求目录且名称一致的原路径。</returns>
    internal static string ListedPath(string prefix, string name, string fullPath)
    {
        ValidateName(name);
        if (!fullPath.StartsWith(prefix, StringComparison.Ordinal) || !fullPath.AsSpan(prefix.Length).SequenceEqual(name))
            throw new InvalidDataException(Translate("目录路径已改变，请刷新。", "Directory path changed. Refresh the listing."));
        return CheckLength(fullPath);
    }

    /// <summary>获得上级目录，根目录保持不变。</summary>
    /// <param name="path">任意绝对路径。</param>
    /// <returns>规范化的上级目录。</returns>
    public static string Parent(string path)
    {
        path = Normalize(path);
        return path[..Math.Max(1, path.LastIndexOf('/'))];
    }

    /// <summary>保护根目录、顶层目录、用户主目录和关键系统目录，实际写权限仍由服务器判断。</summary>
    /// <param name="path">将创建、替换、重命名或删除的条目完整路径。</param>
    /// <returns>允许对该条目执行修改时为真，路径无效时为假。</returns>
    public static bool CanModify(string path)
    {
        try
        {
            var parts = Normalize(path).Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2)
                return false;
            return parts[0] switch
            {
                "bin" or "boot" or "dev" or "etc" or "lib" or "lib32" or "lib64" or "libx32" or "lost+found" or
                "proc" or "root" or "run" or "sbin" or "snap" or "sys" or "usr" => false,
                "home" => parts.Length > 2,
                "var" => parts.Length > 2 && parts[1] is "www" or "tmp" or "opt",
                _ => true
            };
        }
        catch (InvalidDataException)
        {
            return false;
        }
    }

    /// <summary>读取单项属性。SSH.NET 会在 LSTAT 前解析真实路径，因此同时核对返回路径并拒绝链接。</summary>
    /// <param name="client">已验证主机指纹的 SFTP 客户端。</param>
    /// <param name="path">要检查的绝对路径。</param>
    /// <param name="token">中断属性查询的令牌。</param>
    /// <returns>存在的普通条目，只有路径确实不存在才返回空。</returns>
    public static async Task<ISftpFile?> TryGetAsync(SftpClient client, string path, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        path = Normalize(path);
        try
        {
            var file = await client.GetAsync(path, token).ConfigureAwait(false);
            if (file.IsSymbolicLink || file.FullName != path)
                throw new InvalidDataException(Translate("不能通过符号链接访问文件或目录。", "Symbolic links cannot be used to access files or folders."));
            return file;
        }
        catch (SftpPathNotFoundException)
        {
            return null;
        }
    }

    /// <summary>验证实际目录，上传时可从已有父目录开始逐级建立缺失的目录。</summary>
    /// <param name="client">当前文件操作的 SFTP 客户端。</param>
    /// <param name="path">目标目录绝对路径。</param>
    /// <param name="create">是否允许创建缺失的子目录。</param>
    /// <param name="token">用于取消查询与创建的令牌。</param>
    /// <returns>目录已验证或创建完成的任务。</returns>
    public static async Task EnsureDirectoryAsync(SftpClient client, string path, bool create, CancellationToken token)
    {
        path = Normalize(path);
        var missing = new Stack<string>();
        while (true)
        {
            var file = await TryGetAsync(client, path, token).ConfigureAwait(false);
            if (file != null)
            {
                if (!file.IsDirectory)
                    throw new InvalidDataException(Translate("目标不是文件夹。", "The target is not a folder.") + " " + path);
                break;
            }
            if (!create || !CanModify(path))
                throw new DirectoryNotFoundException(Translate("远程目录不存在或不允许创建。", "Remote folder missing or creation not allowed.") + " " + path);
            missing.Push(path);
            path = Parent(path);
        }
        while (missing.TryPop(out string? folder))
        {
            await client.CreateDirectoryAsync(folder, token).ConfigureAwait(false);
            if (await TryGetAsync(client, folder, token).ConfigureAwait(false) is not { IsDirectory: true })
                throw new IOException(Translate("无法确认新建目录。", "Could not verify the new folder.") + " " + folder);
        }
    }

    /// <summary>按 statvfs 的普通用户可用块数与基本块长计算剩余字节数。</summary>
    /// <param name="client">文件页使用的 SFTP 客户端。</param>
    /// <param name="path">已验证的远程目录。</param>
    /// <param name="token">取消空间查询的令牌。</param>
    /// <returns>可用字节数，服务器未提供扩展或无权读取时返回空。</returns>
    public static async Task<long?> FreeBytesAsync(SftpClient client, string path, CancellationToken token) =>
        (await FileSystemAsync(client, path, token).ConfigureAwait(false))?.Free;

    /// <summary>读取目标目录所在文件系统的标识、当前账户可用字节和只读标志。</summary>
    /// <param name="client">用户已确认的 SFTP 会话。</param>
    /// <param name="path">经过验证的实际接收目录。</param>
    /// <param name="token">取消空间查询的令牌。</param>
    /// <returns>服务器的文件系统信息，扩展缺失或数据不可用时为空。</returns>
    internal static async Task<(ulong Id, long Free, bool ReadOnly)?> FileSystemAsync(SftpClient client, string path, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        try
        {
            var status = await client.GetStatusAsync(Normalize(path), token).ConfigureAwait(false);
            if (status.BlockSize == 0)
                return null;
            return (status.Sid, checked((long)(status.AvailableBlocks * status.BlockSize)), status.IsReadOnly);
        }
        catch (Exception e) when (e is NotSupportedException or OverflowException or SftpException)
        {
            token.ThrowIfCancellationRequested();
            return null;
        }
    }
}
