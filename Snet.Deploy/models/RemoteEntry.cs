namespace Snet.Deploy;

/// <summary>远程目录中的一项，保留读取时的属性，避免显示列表时逐行访问服务器。</summary>
/// <param name="Name">文件或目录名。</param>
/// <param name="Path">条目在 Ubuntu 上的绝对路径。</param>
/// <param name="IsDirectory">是否为可浏览的真实目录。</param>
/// <param name="IsLink">是否为符号链接，文件页不进入链接目标。</param>
/// <param name="Size">文件长度，单位为字节。</param>
/// <param name="Modified">转换到当前电脑本地时区的最后修改时间。</param>
/// <param name="Permissions">属主、属组和其他用户的读写执行权限。</param>
/// <param name="Owner">由 SFTP 返回的用户与组编号。</param>
internal sealed record RemoteEntry(string Name, string Path, bool IsDirectory, bool IsLink, long Size,
    DateTime Modified, string Permissions, string Owner)
{
    /// <summary>目录或符号链接即使带压缩后缀，也不显示解压菜单。</summary>
    public bool IsArchive => !IsDirectory && !IsLink && RemoteArchive.FolderName(Name) != null;

    /// <summary>服务器返回普通文件标志，排除设备、管道和套接字。</summary>
    public bool IsRegularFile { get; init; }

    /// <summary>只为已识别的 Ubuntu 安装包提供安装入口。</summary>
    public bool IsInstaller => RemoteInstaller.Supports(this);

    /// <summary>只为可选择运行身份的安装器显示独立管理员入口。</summary>
    public bool IsAdminInstaller => RemoteInstaller.SupportsElevation(this);
}
