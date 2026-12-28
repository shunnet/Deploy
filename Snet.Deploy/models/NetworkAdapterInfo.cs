namespace Snet.Deploy;

/// <summary>单张网卡的只读快照，分别保留内核运行地址和 Netplan 持久地址。</summary>
/// <param name="Name">内核网卡名，作为运行数据与持久配置的关联键。</param>
/// <param name="Kind">有线、无线、回环、桥接、虚拟或其他接口的类型代码。</param>
/// <param name="Connected">采集时链路是否已连接。</param>
/// <param name="Mac">链路层地址，未知时为空。</param>
/// <param name="SpeedMbps">链路速率，单位 Mbps，未报告时为零。</param>
/// <param name="Dhcp4">IPv4 是否使用 DHCP，无法判断时为空。</param>
/// <param name="Gateway">首选默认网关，优先显示 IPv4 地址。</param>
/// <param name="Dns">该接口的 DNS 服务器，按运行态和持久配置顺序合并去重。</param>
/// <param name="Addresses">当前运行的全部 IPv4 和 IPv6 地址，包含前缀长度。</param>
/// <param name="ConfiguredAddresses">已持久化的静态地址，保留暂未生效的地址。</param>
/// <param name="Editable">是否已确认管理地址且具备可安全编辑的持久配置。</param>
/// <param name="Reason">禁止编辑的原因代码，显示时按当前语言翻译。</param>
/// <param name="ProtectedAddresses">云平台管理的地址，不允许通过本工具修改或删除。</param>
internal sealed record NetworkAdapterInfo(string Name, string Kind, bool Connected, string Mac, int SpeedMbps,
    bool? Dhcp4, string Gateway, string[] Dns, string[] Addresses, string[] ConfiguredAddresses, bool Editable, string Reason,
    string[]? ProtectedAddresses = null);
