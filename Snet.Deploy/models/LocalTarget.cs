namespace Snet.Deploy;

/// <summary>
/// 仅在本机保存的目标配置、指纹、私钥路径及审核状态。
/// </summary>
/// <param name="Server">本机部署配置。</param>
/// <param name="Fingerprint">可信 SSH 指纹。</param>
/// <param name="KeyPath">本机私钥路径。</param>
/// <param name="Approved">本机是否确认配置。</param>
public record LocalTarget(Target Server, string Fingerprint, string KeyPath, bool Approved)
{
    /// <summary>绑定当前 Windows 用户和 SSH 身份的 DPAPI 密文，旧版记录为空。</summary>
    public string Credentials { get; init; } = "";
}
