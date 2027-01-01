namespace Snet.Deploy;

/// <summary>合并同一地址的实际运行状态、持久配置和编辑权限。</summary>
/// <param name="address">带前缀长度的 IP。</param>
/// <param name="saved">地址存在于 Netplan。</param>
/// <param name="live">地址已在内核生效。</param>
/// <param name="ssh">接收本次 SSH 连接的本地地址。</param>
/// <param name="managed">此地址由云端配置管理。</param>
/// <param name="editable">可直接编辑或移除的持久 IPv4。</param>
internal sealed class NetworkAddressRow(string address, bool saved, bool live, bool ssh, bool managed, bool editable) : BindNotify
{
    /// <summary>保留网卡原始 IP 及其前缀长度。</summary>
    public string Address { get; } = address;

    /// <summary>地址是否已持久保存。</summary>
    public bool Saved { get; } = saved;

    /// <summary>地址是否在运行中生效。</summary>
    public bool Live { get; } = live;

    /// <summary>是否为受保护的当前 SSH 地址。</summary>
    public bool Ssh { get; } = ssh;

    /// <summary>是否由云端管理。</summary>
    public bool Managed { get; } = managed;

    /// <summary>是否允许编辑或移除该地址。</summary>
    public bool Editable { get; } = editable;

    /// <summary>区分仅实时可见、已配置但未生效及云端托管的地址。</summary>
    public string Source => !Live ? App.Translate("未生效") :
        Managed ? App.Translate("云端托管") :
        Saved ? App.Translate("已配置") : App.Translate("运行中");

    /// <summary>根据同一地址的原始状态刷新来源说明。</summary>
    internal void Relocalize() => OnPropertyChanged(nameof(Source));
}
