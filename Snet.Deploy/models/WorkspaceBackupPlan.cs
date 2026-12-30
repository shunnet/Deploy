namespace Snet.Deploy;

/// <summary>已校验的本机配置备份预览。仅保留密文和清单摘要，避免审核后再从可能已被替换的源文件读取配置。</summary>
/// <param name="encryptedBytes">包含格式标识的完整加密文件。</param>
/// <param name="fileNames">通过白名单校验的配置相对路径。</param>
/// <param name="serverCount">备份中的服务器数。</param>
/// <param name="packageCount">备份中的部署包数。</param>
internal sealed class WorkspaceBackupPlan(byte[] encryptedBytes, string[] fileNames, int serverCount, int packageCount)
{
    /// <summary>用于确认后按原样暂存或恢复的加密文件。</summary>
    internal ReadOnlyMemory<byte> EncryptedBytes { get; } = encryptedBytes;

    /// <summary>准备恢复的配置文件，相对路径统一使用正斜杠。</summary>
    internal IReadOnlyList<string> FileNames { get; } = Array.AsReadOnly(fileNames);

    /// <summary>配置文件总数。</summary>
    internal int Count => FileNames.Count;

    /// <summary>包含的服务器数，单独备份偏好时为零。</summary>
    internal int ServerCount { get; } = serverCount;

    /// <summary>包含的部署包数。</summary>
    internal int PackageCount { get; } = packageCount;

    /// <summary>按主机身份隔离的目录偏好文件数。</summary>
    internal int DirectoryCount => FileNames.Count(name => name.StartsWith("files/", StringComparison.Ordinal));
}
