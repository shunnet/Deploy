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
            return App.Translate("RefreshAdaptersPersistentConfiguration");
        if (!adapter.Editable)
            return App.Translate("AdapterReadOnly");
        if (!snapshot.Adapters.Any(item => item.Addresses.Any(address => IsSshAddress(snapshot, address))))
            return App.Translate("CannotIdentifyCurrentSSHAddressRefresh");
        if (oldAddress == newAddress)
            return App.Translate("StaticIPHasNotChanged");

        string originalIp = "";
        if (oldAddress.Length != 0)
        {
            if (!TryParseCidr(oldAddress, out originalIp) || !adapter.ConfiguredAddresses.Contains(oldAddress))
                return App.Translate("OnlySavedStaticIPv4AddressCan");
            if (IsSshAddress(snapshot, oldAddress))
                return App.Translate("ActiveSSHAddressCannotEditedOr");
            if (adapter.ProtectedAddresses?.Any(address => Host(address) == originalIp) == true)
                return App.Translate("StaticIPCloudManagedEditCloud");
        }
        if (newAddress.Length == 0)
            return "";
        if (!TryParseCidr(newAddress, out string newIp))
            return App.Translate("EnterValidIPv4HostAddressPrefix");
        if (IsSshAddress(snapshot, newAddress))
            return App.Translate("IPUseByActiveSSHConnection");
        if (!adapter.Connected && newIp != originalIp)
            return App.Translate("ConnectAdapterBeforeCheckingDuplicateIP");

        foreach (var item in snapshot.Adapters)
        {
            if (Host(item.Gateway) == newIp)
                return App.Format("IPGatewayFormat", item.Name);
            foreach (string address in item.Addresses.Concat(item.ConfiguredAddresses).Concat(item.ProtectedAddresses ?? []))
            {
                // 只改前缀时，原配置及对应运行地址不构成重复。
                if (item == adapter && address == oldAddress)
                    continue;
                if (Host(address) == newIp)
                    return App.Format("IPAlreadyActiveOrConfiguredFormat", item.Name);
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
