using Snet.Deploy;

/// <summary>使用本地固定样本核对网卡运行信息、持久配置和只读降级路径。</summary>
internal static class NetworkInventoryChecks
{
    /// <summary>检查单个条件并记录离线测试结果。</summary>
    /// <param name="passed">条件是否满足。</param>
    /// <param name="name">不含网络凭据的用例名称。</param>
    private static void Require(bool passed, string name)
    {
        if (!passed)
            throw new InvalidOperationException(name);
        Console.WriteLine("OK " + name);
    }

    /// <summary>不连接远端，分别模拟多网卡、SSH 管理地址异常和配置读取失败。</summary>
    public static void Run()
    {
        const string live = """
            {"sshAddress":"192.0.2.10","bootId":"bb53a527-4e17-40fc-bd31-4337e0ac36ee","adapters":[
              {"name":"lo","kind":"loopback","connected":true,"mac":"","speedMbps":0,"dhcp4":null,"gateway":"","dns":[],"addresses":["127.0.0.1/8","::1/128"]},
              {"name":"eth0","kind":"ethernet","connected":true,"mac":"02:00:00:00:00:00","speedMbps":1000,"dhcp4":true,"gateway":"192.0.2.1","dns":["192.0.2.2"],"addresses":["192.0.2.10/24","2001:db8::10/64"]},
              {"name":"eth1","kind":"ethernet","connected":false,"mac":"","speedMbps":0,"dhcp4":null,"gateway":"","dns":[],"addresses":[]}
            ]}
            """;
        string revision = new('a', 64);
        string plan = """
            {"revision":"REVISION","interfaces":{
              "eth1":{"editable":true,"reason":"","dhcp4":false,"gateway":"198.51.100.1","dns":[],"addresses":["198.51.100.11/24"]},
              "eth0":{"editable":true,"reason":"","dhcp4":true,"gateway":"","dns":["192.0.2.2","2001:db8::2"],"addresses":["192.0.2.12/24","2001:db8:0:0::10/64"],"protectedAddresses":["192.0.2.12/24"]},
              "lo":{"editable":false,"reason":"virtual","dhcp4":null,"gateway":"","dns":[],"addresses":[]}
            }}
            """.Replace("REVISION", revision);
        var result = NetworkInventory.Parse(live, plan);
        var adapter = result.Adapters[1];
        Require(result.Adapters.Length == 3 && !result.Adapters[0].Editable && result.Revision == revision &&
            result.SshAddress == "192.0.2.10" && result.BootId == "bb53a527-4e17-40fc-bd31-4337e0ac36ee",
            "network inventory preserves interface order, SSH endpoint and boot ID");
        Require(adapter.Editable && adapter.Name == "eth0" && adapter.Dhcp4 == true && adapter.SpeedMbps == 1000 &&
            adapter.ProtectedAddresses is ["192.0.2.12/24"] &&
            adapter.Addresses.SequenceEqual(["192.0.2.10/24", "2001:db8::10/64"]) &&
            adapter.ConfiguredAddresses.SequenceEqual(["192.0.2.12/24", "2001:db8::10/64"]) &&
            adapter.Dns.SequenceEqual(["192.0.2.2", "2001:db8::2"]), "DHCP, static CIDRs and per-link DNS remain distinct");
        Require(result.Adapters[2] is { Connected: false, Addresses.Length: 0, ConfiguredAddresses: ["198.51.100.11/24"],
            Gateway: "198.51.100.1", Dhcp4: false }, "disconnected adapter retains saved settings");
        var timedOut = NetworkInventory.Parse(live, """{"error":"timeout"}""");
        var hint = NetworkInventory.DescribeReason("timeout");
        Require(timedOut.Revision.Length == 0 && timedOut.SshAddress == result.SshAddress &&
            timedOut.Adapters.Length == result.Adapters.Length && timedOut.Adapters[1].Addresses.SequenceEqual(adapter.Addresses) &&
            timedOut.Adapters.All(item => !item.Editable && item.Reason == "timeout" && item.ConfiguredAddresses.Length == 0) &&
            hint.Contains("Netplan") && !hint.Contains("sudo") && hint != NetworkInventory.DescribeReason("read_failed"),
            "Netplan timeout preserves live addresses read-only and reports timeout separately from sudo denial");
        foreach (string? bad in new[] { null, "{}", "{", """{"error":"private text"}""", plan.Replace(revision, "bad"), plan.Replace("/24", "/33") })
        {
            var fallback = NetworkInventory.Parse(live, bad);
            Require(fallback.Revision == "" && fallback.Adapters.All(item => !item.Editable && item.Reason != "private text") &&
                fallback.Adapters[1].Addresses.Length == 2, "unavailable Netplan leaves only live network data");
        }
        foreach (string address in new[] { "", "bad", "192.0.2.254" })
        {
            var unknown = NetworkInventory.Parse(live.Replace("\"192.0.2.10\"", $"\"{address}\""), plan);
            Require(unknown.Adapters.All(item => !item.Editable) && unknown.Adapters[1].ConfiguredAddresses.Length == 2,
                "unknown SSH endpoint blocks changes");
        }
        Require(NetworkInventory.Parse(live.Replace("127.0.0.1/8", "192.0.2.10/24"), plan).Adapters.All(item => !item.Editable),
            "ambiguous SSH endpoint blocks changes");
        Require(NetworkInventory.Parse(live.Replace("\"192.0.2.10\"", "\"::ffff:192.0.2.10\""), plan).SshAddress == "192.0.2.10",
            "mapped SSH endpoint resolves to IPv4");
        bool rejected = false;
        try { NetworkInventory.Parse(live.Replace("eth1", "eth0"), plan); }
        catch (InvalidDataException) { rejected = true; }
        Require(rejected, "duplicate live interface names rejected");
    }
}
