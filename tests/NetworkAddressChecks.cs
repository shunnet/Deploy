using Snet.Deploy;

/// <summary>用模拟网卡快照验证固定地址变更，不需要 SSH、管理员权限或网络连接。</summary>
internal static class NetworkAddressChecks
{
    /// <summary>检查多个地址、动态租约、持久配置、管理连接与 IPv4 边界。</summary>
    public static void Run()
    {
        const string ssh = "192.168.10.11/24";
        const string secondary = "192.168.10.31/24";
        const string pending = "192.168.10.41/24";
        const string next = "192.168.10.51/24";
        var primary = new NetworkAdapterInfo("enp3s0", "ethernet", true, "", 1000, false, "192.168.10.1", [],
            [ssh, secondary, "2001:db8::1/64"], [ssh, secondary, pending, "2001:db8::1/64"], true, "");
        var dhcp = new NetworkAdapterInfo("enp4s0", "ethernet", true, "", 1000, true, "192.168.20.1", [],
            ["192.168.20.15/24"], ["192.168.20.16/24"], true, "");
        var snapshot = new NetworkSnapshot(new string('a', 64), "::ffff:192.168.10.11", [primary, dhcp]);
        Check(snapshot, primary, "", next, true);
        Check(snapshot, primary, secondary, next, true);
        Check(snapshot, primary, secondary, "192.168.10.31/26", true);
        Check(snapshot, primary, secondary, "", true);
        Check(snapshot, primary, pending, next, true);
        Check(snapshot, dhcp, "", "192.168.20.17/24", true);
        Check(snapshot, dhcp, "192.168.20.15/24", "", false);
        Check(snapshot, primary, "", "", false);
        Check(snapshot, primary, secondary, secondary, false);
        Check(snapshot, primary, "2001:db8::1/64", "", false);
        Check(snapshot, primary, ssh, "", false);
        Check(snapshot, primary, ssh, "192.168.10.11/25", false);
        Check(snapshot, primary, ssh, next, false);
        Check(snapshot, primary, secondary, "192.168.10.11/32", false);
        Check(snapshot with { SshAddress = "" }, primary, "", next, false);
        Check(snapshot with { SshAddress = "192.0.2.1" }, primary, "", next, false);
        Check(snapshot with { Revision = "" }, primary, "", next, false);
        Check(snapshot, primary with { Name = "stale" }, "", next, false);
        var locked = dhcp with { Editable = false };
        Check(snapshot with { Adapters = [primary, locked] }, locked, "", next, false);
        var cloud = primary with { ProtectedAddresses = [pending] };
        var managed = snapshot with { Adapters = [cloud, dhcp] };
        Check(managed, cloud, pending, "", false);
        Check(managed, cloud, pending, "192.168.10.41/25", false);
        Check(managed, cloud, pending, next, false);
        Check(managed, cloud, secondary, next, true);
        Check(managed, cloud, "", next, true);
        var unplugged = dhcp with { Connected = false };
        Check(snapshot with { Adapters = [primary, unplugged] }, unplugged, "", next, false);

        foreach (string conflict in new[] { "192.168.10.1/24", "192.168.20.1/24", "192.168.20.15/25",
            "192.168.20.16/24", "192.168.10.31/25", "192.168.10.41/25" })
            Check(snapshot, primary, "", conflict, false);
        foreach (string invalid in new[] { "0.0.0.0/24", "127.0.0.1/8", "169.254.10.11/16", "224.0.0.1/24",
            "240.0.0.1/24", "255.255.255.255/32", "192.168.10.0/24", "192.168.10.255/24", "192.168.10.127/26",
            "192.168.10.128/26", "192.168.10.5", "192.168.10.5/0", "192.168.10.5/33", "192.168.10.5/08",
            "192.168.10.5/+8", "192.168.10.5/2 ", "192.168.10.5/24/25", "192.168.10.256/24", "192.168.010.5/24",
            "192.168.10.005/24", "192.168.5/24", "3232238085/24", "0xc0.168.10.5/24", "2001:db8::2/64" })
            Check(snapshot, primary, "", invalid, false);
        foreach (string valid in new[] { "192.168.10.0/31", "192.168.10.255/31", "192.168.10.0/32", "192.168.10.255/23" })
            Check(snapshot, primary, "", valid, true);
        if (!NetworkAddressRules.IsSshAddress(snapshot, ssh) ||
            !NetworkAddressRules.IsSshAddress(snapshot with { SshAddress = "192.168.10.11" }, "::ffff:192.168.10.11/128") ||
            !NetworkAddressRules.IsSshAddress(snapshot with { SshAddress = "2001:db8::1" }, "2001:0db8::1/64") ||
            NetworkAddressRules.IsSshAddress(snapshot, secondary))
            throw new InvalidOperationException("SSH address normalization");
        Console.WriteLine("OK static IPv4 validation, SSH protection and cross-adapter conflicts");
    }

    /// <summary>校验每项拟变更是否符合预期，发现差异时显示模拟输入和实际提示。</summary>
    /// <param name="snapshot">当前场景的模拟快照。</param>
    /// <param name="adapter">选中的网卡。</param>
    /// <param name="oldAddress">原地址或新增时的空字符串。</param>
    /// <param name="newAddress">新地址或删除时的空字符串。</param>
    /// <param name="accepted">是否应当允许此操作。</param>
    private static void Check(NetworkSnapshot snapshot, NetworkAdapterInfo adapter, string oldAddress, string newAddress, bool accepted)
    {
        string result = NetworkAddressRules.Validate(snapshot, adapter, oldAddress, newAddress);
        if ((result.Length == 0) != accepted)
            throw new InvalidOperationException($"{adapter.Name} {oldAddress} -> {newAddress}, expected {accepted}, got '{result}'");
    }
}
