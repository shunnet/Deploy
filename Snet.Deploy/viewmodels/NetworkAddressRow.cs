namespace Snet.Deploy;

/// <summary>合并同一地址的实际运行状态、持久配置和编辑权限。</summary>
/// <param name="Address">带前缀长度的 IP。</param>
/// <param name="Saved">地址存在于 Netplan。</param>
/// <param name="Live">地址已在内核生效。</param>
/// <param name="Ssh">接收本次 SSH 连接的本地地址。</param>
/// <param name="Managed">此地址由云端配置管理。</param>
/// <param name="Editable">可直接编辑或移除的持久 IPv4。</param>
internal sealed record NetworkAddressRow(string Address, bool Saved, bool Live, bool Ssh, bool Managed, bool Editable)
{
    /// <summary>区分仅实时可见、已配置但未生效及云端托管的地址。</summary>
    public string Source => !Live ? Translate("未生效", "Inactive") :
        Managed ? Translate("云端托管", "Managed") :
        Saved ? Translate("已配置", "Saved") : Translate("运行中", "Live");
}
