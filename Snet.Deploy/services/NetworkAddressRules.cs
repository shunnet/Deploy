using System.Buffers.Binary;
using System.Globalization;
using System.Net;
using System.Net.Sockets;

namespace Snet.Deploy;

/// <summary>按已读取的网卡快照预检单个固定 IPv4 变更，远端应用前仍需重新核对配置和地址冲突。</summary>
internal static class NetworkAddressRules
{
    /// <summary>校验新增、替换或移除一个固定 IPv4 地址的请求。</summary>
    /// <param name="snapshot">同一次读取的 SSH 地址、配置版本与全部网卡。</param>
    /// <param name="adapter">这次操作选中的网卡。</param>
    /// <param name="oldAddress">原持久配置中的 IPv4/CIDR，新增时为空。</param>
    /// <param name="newAddress">拟设置的 IPv4/CIDR，移除时为空。</param>
    /// <returns>合法时返回空字符串，否则返回当前语言的提示。</returns>
    internal static string Validate(NetworkSnapshot snapshot, NetworkAdapterInfo adapter, string oldAddress, string newAddress)
    {
        if (!snapshot.Adapters.Contains(adapter) || string.IsNullOrEmpty(snapshot.Revision))
            return Translate("请重新读取网卡和持久配置。", "Refresh the adapters and persistent configuration.");
        if (!adapter.Editable)
            return Translate("该网卡为只读，不能修改固定 IP。", "This adapter is read-only.");
        if (!snapshot.Adapters.Any(item => item.Addresses.Any(address => IsSshAddress(snapshot, address))))
            return Translate("无法确认当前 SSH 地址，请刷新网卡后重试。", "Cannot identify the current SSH address. Refresh the adapters.");
        if (oldAddress == newAddress)
            return Translate("固定 IP 没有变化。", "The static IP has not changed.");

        string originalIp = "";
        if (oldAddress.Length != 0)
        {
            if (!TryParseCidr(oldAddress, out originalIp) || !adapter.ConfiguredAddresses.Contains(oldAddress))
                return Translate("只能修改或移除已保存的固定 IPv4 地址。", "Only a saved static IPv4 address can be edited or removed.");
            if (IsSshAddress(snapshot, oldAddress))
                return Translate("不能修改或移除当前 SSH 连接使用的地址。", "The active SSH address cannot be edited or removed.");
            if (adapter.ProtectedAddresses?.Any(address => Host(address) == originalIp) == true)
                return Translate("此固定 IP 由云端托管，请在云平台修改。", "This static IP is cloud-managed. Edit it in the cloud console.");
        }
        if (newAddress.Length == 0)
            return "";
        if (!TryParseCidr(newAddress, out string newIp))
            return Translate("请输入可用的 IPv4 主机地址和 1–32 的前缀长度，例如 192.168.10.41/24。", "Enter a valid IPv4 host address with a prefix of 1–32, e.g. 192.168.10.41/24.");
        if (IsSshAddress(snapshot, newAddress))
            return Translate("该 IP 正用于当前 SSH 连接。", "This IP is in use by the active SSH connection.");
        if (!adapter.Connected && newIp != originalIp)
            return Translate("网卡未连接，暂时无法检测新 IP 是否冲突。", "Connect the adapter before checking for duplicate IP addresses.");

        foreach (var item in snapshot.Adapters)
        {
            if (Host(item.Gateway) == newIp)
                return Translate($"该 IP 是 {item.Name} 的网关。", $"This IP is the gateway of {item.Name}.");
            foreach (string address in item.Addresses.Concat(item.ConfiguredAddresses).Concat(item.ProtectedAddresses ?? []))
            {
                // 只改前缀时，原配置及对应运行地址不构成重复。
                if (item == adapter && address == oldAddress)
                    continue;
                if (Host(address) == newIp)
                    return Translate($"该 IP 已在网卡 {item.Name} 上使用或配置。", $"This IP is already active or configured on {item.Name}.");
            }
        }
        return "";
    }

    /// <summary>忽略前缀长度，识别 SSH 使用的地址，包括映射为 IPv6 的 IPv4。</summary>
    /// <param name="snapshot">提供服务器端 SSH 地址的网卡快照。</param>
    /// <param name="address">待比较的 IP 或 CIDR。</param>
    /// <returns>当前 SSH 会话通过指定地址连接时返回真。</returns>
    internal static bool IsSshAddress(NetworkSnapshot snapshot, string address) =>
        Host(snapshot.SshAddress) is { } ssh && ssh == Host(address);

    /// <summary>提取规范主机地址，用于比较不同前缀和不同表示法的相同 IP。</summary>
    /// <param name="address">网卡、远端连接或网关地址。</param>
    /// <returns>规范地址字符串，无法解析时返回空引用。</returns>
    private static string? Host(string address)
    {
        int slash = address.IndexOf('/');
        if (!IPAddress.TryParse(slash < 0 ? address : address[..slash], out var ip))
            return null;
        return (ip.IsIPv4MappedToIPv6 ? ip.MapToIPv4() : ip).ToString();
    }

    /// <summary>仅接收规范点分十进制和十进制前缀，拒绝特殊地址与有广播子网的两个保留端点。</summary>
    /// <param name="address">待校验的 IPv4/CIDR。</param>
    /// <param name="host">校验通过后的点分十进制地址。</param>
    /// <returns>可用作固定 IPv4 的主机地址时返回真。</returns>
    private static bool TryParseCidr(string address, out string host)
    {
        host = "";
        int slash = address.IndexOf('/');
        if (slash is < 7 or > 15 || address.Length - slash is < 2 or > 3)
            return false;
        host = address[..slash];
        string length = address[(slash + 1)..];
        if (!IPAddress.TryParse(host, out var ip) || ip.AddressFamily != AddressFamily.InterNetwork || ip.ToString() != host ||
            !int.TryParse(length, NumberStyles.None, CultureInfo.InvariantCulture, out int prefix) ||
            prefix is < 1 or > 32 || prefix.ToString(CultureInfo.InvariantCulture) != length)
            return false;

        byte[] bytes = ip.GetAddressBytes();
        if (bytes[0] is 0 or 127 or >= 224 || (bytes[0] == 169 && bytes[1] == 254))
            return false;
        // 点对点 /31 的两个端点和 /32 的单主机地址均可使用。
        if (prefix >= 31)
            return true;
        uint hostMask = uint.MaxValue >> prefix;
        uint hostBits = BinaryPrimitives.ReadUInt32BigEndian(bytes) & hostMask;
        return hostBits != 0 && hostBits != hostMask;
    }
}
