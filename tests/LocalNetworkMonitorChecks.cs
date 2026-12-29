using System.Net;
using System.Net.NetworkInformation;
using Snet.Deploy;

/// <summary>使用虚拟路由和网卡状态验证本机断线判定，不访问真实网络或修改网卡。</summary>
internal static class LocalNetworkMonitorChecks
{
    /// <summary>检查出口匹配、双网卡隔离、共享出口以及无法确认的情况。</summary>
    /// <param name="require">检查宿主提供的断言和结果报告委托。</param>
    internal static void Run(Action<bool, string> require)
    {
        var ipv4 = IPAddress.Parse("192.0.2.12");
        var ipv6 = IPAddress.Parse("2001:db8::2");
        (string Id, IPAddress Address)[] sources = [("lan", ipv4), ("wifi", ipv6)];
        require(LocalNetworkMonitor.MatchSource(ipv4, sources) == "lan" &&
            LocalNetworkMonitor.MatchSource(ipv6, sources) == "wifi", "Local routes select the matching IPv4 or IPv6 adapter");
        require(LocalNetworkMonitor.MatchSource(ipv4, [.. sources, ("vpn", ipv4)]) == null &&
            LocalNetworkMonitor.MatchSource(ipv6, []) == null, "Unknown or ambiguous source adapters defer to SSH");

        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        var wireless = Guid.NewGuid();
        var watched = new Dictionary<Guid, string>
        {
            [first] = "lan", [second] = "lan", [wireless] = "wifi", [Guid.NewGuid()] = ""
        };
        var lost = LocalNetworkMonitor.FindLost(watched, [("lan", OperationalStatus.Down), ("wifi", OperationalStatus.Up)]);
        require(lost.ToHashSet().SetEquals([first, second]), "Cable loss affects all sessions using the cable only");
        require(LocalNetworkMonitor.FindLost(watched, [("lan", OperationalStatus.Unknown), ("vpn", OperationalStatus.Down)]).Length == 0,
            "Missing, unknown and unrelated adapters never disconnect sessions");
        watched.Remove(first);
        lost = LocalNetworkMonitor.FindLost(watched, [("lan", OperationalStatus.LowerLayerDown), ("wifi", OperationalStatus.NotPresent)]);
        require(lost.ToHashSet().SetEquals([second, wireless]), "Only live watches are notified for explicit link loss");
    }
}
