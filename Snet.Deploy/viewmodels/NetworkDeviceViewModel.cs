using MaterialDesignThemes.Wpf;

namespace Snet.Deploy;

/// <summary>设置页左侧的网卡和右侧按地址合并的详情。</summary>
internal sealed class NetworkDeviceViewModel : BindNotify
{
    readonly NetworkReceipt? lastChange;
    readonly string bootId;

    /// <summary>根据同一次采集的数据生成稳定的列表和保护标记。</summary>
    /// <param name="snapshot">整台服务器的网络快照。</param>
    /// <param name="info">本接口的实时及持久配置。</param>
    /// <param name="receipt">本机保存的最近一次变更校验记录。</param>
    public NetworkDeviceViewModel(NetworkSnapshot snapshot, NetworkAdapterInfo info, NetworkReceipt? receipt)
    {
        Info = info;
        Rows = info.ConfiguredAddresses.Union(info.Addresses).Select(address =>
        {
            bool ssh = NetworkAddressRules.IsSshAddress(snapshot, address);
            bool saved = info.ConfiguredAddresses.Contains(address);
            bool managed = info.ProtectedAddresses?.Contains(address) == true;
            return new NetworkAddressRow(address, saved, info.Addresses.Contains(address), ssh, managed,
                info.Editable && saved && !managed && !ssh && !address.Contains(':'));
        }).OrderByDescending(row => row.Ssh).ToArray();
        lastChange = receipt;
        bootId = snapshot.BootId;
    }

    /// <summary>网卡的原始数据。</summary>
    public NetworkAdapterInfo Info { get; }

    /// <summary>该接口所有运行和持久地址，当前 SSH 地址排在最前。</summary>
    public NetworkAddressRow[] Rows { get; }

    /// <summary>是否承载当前 SSH 连接。</summary>
    public bool IsSsh => Rows.Any(row => row.Ssh);

    /// <summary>上次设置后的持久性复核结果。</summary>
    public string Verification => lastChange?.Verify(bootId, Info) ?? "";

    /// <summary>显示网卡类别的图标。</summary>
    public PackIconKind Icon => Info.Kind switch
    {
        "ethernet" => PackIconKind.Ethernet,
        "wifi" => PackIconKind.Wifi,
        "loopback" => PackIconKind.Sync,
        _ => PackIconKind.Lan
    };

    /// <summary>网卡类别和已知链路速率。</summary>
    public string Summary => (Info.Kind switch
    {
        "wifi" => App.Translate("无线"),
        "ethernet" => App.Translate("有线"),
        "bridge" => App.Translate("网桥"),
        "virtual" => App.Translate("虚拟网卡"),
        "loopback" => App.Translate("本机回环"),
        _ => App.Translate("其他")
    }) + (Info.Connected && Info.SpeedMbps > 0 ? Info.SpeedMbps % 1000 == 0
        ? $" · {Info.SpeedMbps / 1000} Gbps" : $" · {Info.SpeedMbps} Mbps" : "");

    /// <summary>链路连接状态与 SSH 身份验证彼此独立。</summary>
    public string Link => Info.Connected ? App.Translate("Up") : App.Translate("Down");

    /// <summary>区分 DHCP、固定地址和混合配置。</summary>
    public string Mode => Info.Dhcp4 switch
    {
        true when Info.ConfiguredAddresses.Any(ip => !ip.Contains(':')) => App.Translate("DHCPStatic"),
        true => "DHCP",
        false when Info.ConfiguredAddresses.Any(ip => !ip.Contains(':')) => App.Translate("手动配置"),
        false => App.Translate("DHCPOff"),
        _ => "—"
    };

    /// <summary>默认路由的下一跳。</summary>
    public string Gateway => Info.Gateway.Length == 0 ? "—" : Info.Gateway;

    /// <summary>接口关联的名称服务器。</summary>
    public string Dns => Info.Dns.Length == 0 ? "—" : string.Join(", ", Info.Dns);

    /// <summary>显示硬件地址。</summary>
    public string Mac => "MAC  " + (Info.Mac.Length == 0 ? "—" : Info.Mac);

    /// <summary>解释只读限制，或说明当前管理地址的保护方式。</summary>
    public string Hint => !Info.Editable ? NetworkInventory.DescribeReason(Info.Reason) :
        IsSsh ? App.Translate("SSHAddressLockedAddingIPKeeps") :
        App.Translate("AddStaticIPv4AddressesWithoutReplacing");

    /// <summary>仅通知依赖语言的绑定，避免重建地址集合或改变滚动位置。</summary>
    internal void Relocalize()
    {
        OnPropertyChanged(nameof(Summary));
        OnPropertyChanged(nameof(Link));
        OnPropertyChanged(nameof(Mode));
        OnPropertyChanged(nameof(Hint));
        OnPropertyChanged(nameof(Verification));
        foreach (var row in Rows)
            row.Relocalize();
    }
}
