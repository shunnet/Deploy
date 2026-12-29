using System.Text.Json;

namespace Snet.Deploy;

/// <summary>按当前主机和页签管理网络读取和经确认的变更，禁止跨主机复用快照。</summary>
internal sealed partial class MainWindowModel
{
    UiCancellation? networkSource;
    IAsyncRelayCommand? refreshNetworkCommand;

    /// <summary>当前主机已经通过 SSH 验证且打开了设置。</summary>
    public bool NetworkVisible => Tab == 3 && HasConnection(Current);

    /// <summary>本次读取的编辑副本，未连接或切换时立即清空。</summary>
    public NetworkEditorViewModel? Network
    {
        get => GetProperty(() => Network);
        private set => SetProperty(() => Network, value);
    }

    /// <summary>首次加载、提交中或读取失败时的说明。</summary>
    public string NetworkStatus
    {
        get => GetProperty(() => NetworkStatus) ?? "";
        private set => SetProperty(() => NetworkStatus, value);
    }

    /// <summary>手动重新读取时优先保留当前网卡。</summary>
    public IAsyncRelayCommand RefreshNetworkCommand => refreshNetworkCommand ??= new AsyncRelayCommand(() =>
        Current is { } target && networkSource == null ? LoadNetworkAsync(target, Network?.Selected.Info.Name) : Task.CompletedTask);

    /// <summary>使旧响应失效，已确认的修改由独立的任务生命周期保护。</summary>
    void CancelNetworkRead()
    {
        var source = networkSource;
        networkSource = null;
        UiCancellation.Request(source);
        Network = null;
        NetworkStatus = "";
    }

    /// <summary>一次性读取所有接口和本机复核记录，不使用监控定时器。</summary>
    /// <param name="target">打开页面时选中的服务器。</param>
    /// <param name="preferred">希望恢复选中的接口名称。</param>
    /// <returns>读取结束或被后续选择替代的任务。</returns>
    async Task LoadNetworkAsync(Target target, string? preferred = null)
    {
        if (closing || !NetworkVisible || !ReferenceEquals(Current, target))
            return;
        CancelNetworkRead();
        if (active.ContainsKey(target) && target.State == "设置网络")
        {
            NetworkStatus = Translate("正在验证网络变更…", "Verifying network changes…");
            return;
        }
        await using var source = new UiCancellation(lifetime.Token);
        networkSource = source;
        NetworkStatus = Translate("正在读取网卡与 IP 地址…", "Reading adapters and IP addresses…");
        await using var remote = new Remote(target);
        try
        {
            if (!preview)
                target.RequireVerifiedConnection();
            var snapshot = preview ? DemoNetwork(target) : await NetworkPlan.ReadAsync(remote, source.Token);
            Dictionary<string, NetworkReceipt> receipts = preview ? [] :
                await Task.Run(() => LoadReceipts(target, snapshot, source.Token), source.Token);
            if (networkSource != source || !NetworkVisible || !ReferenceEquals(Current, target))
                return;
            Network = new NetworkEditorViewModel(snapshot, preferred, receipts, SubmitNetworkAsync);
            NetworkStatus = "";
            if (snapshot.Adapters.Any(adapter => adapter.Reason == "timeout"))
                Log(target.Name + " · " + NetworkInventory.DescribeReason("timeout"), "Warn", target);
        }
        catch (Exception) when (source.IsCancellationRequested) { }
        catch (Exception error) when (error is TimeoutException or Renci.SshNet.Common.SshOperationTimeoutException)
        {
            NetworkStatus = Translate("读取网卡与 IP 地址超时，请刷新重试。", "Reading adapters and IP addresses timed out. Refresh to retry.");
            Log(target.Name + " · " + NetworkStatus, "Warn", target);
        }
        catch (Exception error)
        {
            if (!preview && !remote.IsConnected && !IsolatedReadFailure(target))
                MarkDisconnected(target);
            else
                NetworkStatus = Translate("无法读取网卡，请检查 ip 和 python3 后刷新。", "Check ip and python3, then refresh the adapters.");
            Log(target.Name + " · " + error.Message, "Error", target: target);
        }
        finally
        {
            if (networkSource == source)
                networkSource = null;
        }
    }

    /// <summary>仅读取本机对应主机和网卡的上次回执，损坏的可选回执不应阻碍清单显示。</summary>
    /// <param name="target">已核对指纹的目标。</param>
    /// <param name="snapshot">本次网络读取结果。</param>
    /// <param name="token">离开页面时取消。</param>
    /// <returns>按接口名称索引的复核记录。</returns>
    static Dictionary<string, NetworkReceipt> LoadReceipts(Target target, NetworkSnapshot snapshot, CancellationToken token)
    {
        Dictionary<string, NetworkReceipt> result = [];
        foreach (var adapter in snapshot.Adapters)
        {
            token.ThrowIfCancellationRequested();
            string file = NetworkReceipt.FilePath(Config.Root, target, adapter);
            try
            {
                if (File.Exists(file) && JsonSerializer.Deserialize<NetworkReceipt>(File.ReadAllText(file)) is { } record)
                    result[adapter.Name] = record;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) { }
        }
        return result;
    }

    /// <summary>对指定网卡的一处变化二次确认，复用服务器互斥和取消控制，结束后重新读取。</summary>
    /// <param name="editor">创建本次编辑的快照。</param>
    /// <param name="oldAddress">被修改或移除的固定 IP。</param>
    /// <param name="newAddress">新增或替换的固定 IP。</param>
    /// <returns>确认、试运行、持久化和重新载入的任务。</returns>
    Task SubmitNetworkAsync(NetworkEditorViewModel editor, string oldAddress, string newAddress) => RunGuardedAsync(async () =>
    {
        if (!NetworkVisible || Network != editor || Current is not { } target || closing)
            return;
        if (!Writable())
        {
            editor.Error = Translate("离线演示不会修改服务器。", "Offline preview leaves the server unchanged.");
            return;
        }
        var adapter = editor.Selected.Info;
        var snapshot = editor.Snapshot;
        string change = (oldAddress.Length == 0 ? "＋" : oldAddress + "  →  ") +
            (newAddress.Length == 0 ? Translate("移除", "Remove") : newAddress);
        if (!await dialogs.ConfirmAsync(Translate("确认修改固定 IP", "Confirm static IP change"),
            $"{target.Name}  ·  {target.Host}  /  {adapter.Name}\n{change}\nSSH  {snapshot.SshAddress}\n\n" +
            Translate("应用 Netplan 可能短暂中断网络。将先备份并试运行，重新连接 SSH 验证通过后保存。120 秒内未确认将自动尝试恢复。",
                "Netplan may interrupt connectivity. A backup and trial precede verification over a new SSH connection. Recovery is scheduled after 120 seconds without confirmation.")))
            return;
        if (closing || !NetworkVisible || Network != editor || !ReferenceEquals(Current, target) || editor.Selected.Info != adapter)
            return;
        Network = null;
        NetworkStatus = Translate("正在验证网络变更…", "Verifying network changes…");
        await RunOperationAsync(target, "设置网络", async token =>
        {
            string backup = await NetworkPlan.ApplyAsync(target, snapshot, adapter, oldAddress, newAddress, token);
            string[] expected = adapter.ConfiguredAddresses.Where(ip => !ip.Contains(':') && ip != oldAddress)
                .Append(newAddress).Where(ip => ip.Length != 0).ToArray();
            try
            {
                var receipt = new NetworkReceipt(snapshot.BootId, expected, oldAddress);
                var path = NetworkReceipt.FilePath(Config.Root, target, adapter);
                await Task.Run(() => receipt.SaveAsync(path));
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                Log(Translate("本机无法保存重启复核记录。", "Could not save the local reboot verification record."), "Warn", target: target);
            }
            return $"{adapter.Name}  {change}  ·  " + Translate("网络已验证，备份 ", "Network verified. Backup ") + backup;
        }, "已连接");
        if (!closing && ReferenceEquals(Current, target) && NetworkVisible && networkSource == null)
            await LoadNetworkAsync(target, adapter.Name);
    });

    /// <summary>提供独立的演示快照，不接触服务器或本机配置。</summary>
    /// <param name="target">演示列表中的当前目标。</param>
    /// <returns>包含多地址、DHCP、断开和虚拟接口的离线数据。</returns>
    static NetworkSnapshot DemoNetwork(Target target)
    {
        string[] fixedIps = [target.Host + "/24", "192.168.10.31/24"];
        return new(new string('a', 64), target.Host,
        [
            new("enp3s0", "ethernet", true, "00:16:3E:2A:70:11", 1000, false, "192.168.10.1", ["192.168.10.1"], fixedIps, fixedIps, true, ""),
            new("enp4s0", "ethernet", true, "00:16:3E:2A:70:12", 1000, true, "", ["192.168.20.1"], ["192.168.20.15/24", "fe80::1/64"], [], true, ""),
            new("wlp2s0", "wifi", false, "00:16:3E:2A:70:13", 0, true, "", [], [], [], false, "managed"),
            new("docker0", "bridge", true, "02:42:AC:11:00:01", 0, null, "", [], ["172.17.0.1/16"], [], false, "virtual"),
            new("lo", "loopback", true, "", 0, null, "", [], ["127.0.0.1/8", "::1/128"], [], false, "virtual")
        ]);
    }
}
