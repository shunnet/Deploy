using System.Text;
using System.Text.Json;
using Snet.Deploy;

/// <summary>离线验证网卡变更的本机回执、请求封装和编辑交互，不执行系统命令。</summary>
internal static class NetworkChangeChecks
{
    /// <summary>记录通过的场景，失败时仅报告测试名称。</summary>
    /// <param name="condition">待验证的条件。</param>
    /// <param name="label">测试场景。</param>
    static void Require(bool condition, string label)
    {
        if (!condition)
            throw new InvalidOperationException(label);
        Console.WriteLine("OK " + label);
    }

    /// <summary>模拟有管理地址、云托管地址、多组静态和动态地址的双网卡主机。</summary>
    /// <param name="root">测试入口创建并负责清理的临时目录。</param>
    /// <returns>本地回执和交互检查完成任务。</returns>
    public static async Task RunAsync(string root)
    {
        var target = new Target
        {
            Host = "192.0.2.10", Pin = "test-fingerprint", UserService = true,
            Secret = Guid.NewGuid().ToString("N"), SudoPassword = Guid.NewGuid().ToString("N")
        };
        var main = new NetworkAdapterInfo("eth0", "ethernet", true, "02:00:00:00:00:10", 1000, true, "192.0.2.1", [],
            ["192.0.2.10/24", "192.0.2.11/24", "192.0.2.12/24", "192.0.2.13/24", "2001:db8::10/64"],
            ["192.0.2.11/24", "192.0.2.10/24", "192.0.2.12/24", "2001:db8::10/64"], true, "", ["192.0.2.12/24"]);
        var other = new NetworkAdapterInfo("br0", "bridge", false, "", 0, null, "", [], [], ["198.51.100.5/24"], false, "virtual");
        var snapshot = new NetworkSnapshot(new string('a', 64), target.Host, [other, main], Guid.NewGuid().ToString("D"));
        var receipt = new NetworkReceipt(snapshot.BootId, ["192.0.2.11/24"], "192.0.2.14/24");
        bool blocked = false;
        try { await NetworkPlan.ApplyAsync(target, snapshot, main, "", "192.0.2.23/24", CancellationToken.None); }
        catch (InvalidOperationException) { blocked = true; }
        Require(blocked, "network changes require a verified SSH session");
        CheckCommand(target);
        CheckBackup();
        await CheckReceiptAsync(root, target, main, receipt);
        await CheckEditorAsync(snapshot, receipt);
    }

    /// <summary>逐层核对封装的脚本和请求，确保操作白名单、嵌入资源与凭据隔离。</summary>
    /// <param name="target">仅携带随机测试值的主机副本。</param>
    static void CheckCommand(Target target)
    {
        using var remote = new Remote(target);
        using var resource = typeof(NetworkPlan).Assembly.GetManifestResourceStream("Snet.Deploy.netplan.py")
            ?? throw new InvalidOperationException("missing network change script");
        using var bytes = new MemoryStream();
        resource.CopyTo(bytes);
        string source = Convert.ToBase64String(bytes.ToArray());
        var request = new { device = "eth0", revision = new string('b', 64), old = "", @new = "192.0.2.25/24" };
        string payload = Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(request));
        foreach (string action in new[] { "read", "apply", "confirm", "rollback" })
        {
            string command = NetworkPlan.Command(remote, action, request);
            const string start = "bash -c \"$(echo ";
            const string end = " | base64 -d)\"";
            string script = Encoding.UTF8.GetString(Convert.FromBase64String(command[start.Length..^end.Length]));
            Require(command.StartsWith(start) && command.EndsWith(end) && bytes.Length > 0 &&
                script.StartsWith(remote.AdminPrefix(true) + "elevate /usr/bin/python3 -I ") &&
                script.Contains($"base64.b64decode('{source}')") && script.Contains($" {action} '{payload}'") &&
                !script.Contains(target.Secret) && !script.Contains(target.SudoPassword) && !remote.IsConnected,
                $"network {action} embeds only the packaged script and data without session credentials");
        }
        foreach (string unsupported in new[] { "", "Read", "apply extra" })
        {
            bool rejected = false;
            try { NetworkPlan.Command(remote, unsupported, request); }
            catch (ArgumentOutOfRangeException ex) when (ex.ParamName == "action") { rejected = true; }
            Require(rejected, "network action must be explicitly supported");
        }
    }

    /// <summary>成功回执必须携带备份路径，错误优先于路径且不得原样回显未知错误。</summary>
    static void CheckBackup()
    {
        const string backup = "/var/lib/snet-deploy-network/0123456789abcdef0123456789abcdef";
        Require(NetworkPlan.GetBackup(JsonSerializer.Serialize(new { backup })) == backup, "network backup path returned");
        foreach (string response in new[]
        {
            "{}", """{"backup":null}""", """{"backup":"/"}""", """{"backup":"relative"}""", """{"backup":"/bad\npath"}""",
            JsonSerializer.Serialize(new { backup = backup[..^1] }),
            JsonSerializer.Serialize(new { backup = backup + "0" }),
            JsonSerializer.Serialize(new { backup = backup[..^1] + "F" }),
            JsonSerializer.Serialize(new { backup = backup[..^1] + "g" }),
            JsonSerializer.Serialize(new { backup = backup.Replace("snet-deploy-network", "snet-deploy-networks") }),
            JsonSerializer.Serialize(new { backup = backup + "/other" }),
            JsonSerializer.Serialize(new { backup, error = "stale" }), JsonSerializer.Serialize(new { backup, error = "unexpected-private-text" })
        })
        {
            bool rejected = false;
            try { NetworkPlan.GetBackup(response); }
            catch (InvalidDataException ex) { rejected = !ex.Message.Contains("unexpected-private-text"); }
            Require(rejected, "network change rejects malformed backup or failed response");
        }
    }

    /// <summary>验证本机记录按主机和接口隔离、原子替换，并分别核实重启和地址状态。</summary>
    /// <param name="root">隔离的工作目录。</param>
    /// <param name="target">测试主机。</param>
    /// <param name="adapter">测试主机的管理接口。</param>
    /// <param name="receipt">预期持久化的最近一次变更。</param>
    /// <returns>临时文件检查完成任务。</returns>
    static async Task CheckReceiptAsync(string root, Target target, NetworkAdapterInfo adapter, NetworkReceipt receipt)
    {
        string path = NetworkReceipt.FilePath(root, target, adapter);
        Require(Path.GetDirectoryName(path) == Path.Combine(root, "network") &&
            NetworkReceipt.FilePath(root, target with { Pin = "other" }, adapter) != path &&
            NetworkReceipt.FilePath(root, target, adapter with { Name = "eth1" }) != path &&
            NetworkReceipt.FilePath(root, target, adapter with { Mac = "" }) != path,
            "network receipts isolated by host identity and adapter");
        await (receipt with { Expected = [] }).SaveAsync(path);
        await receipt.SaveAsync(path);
        string data = await File.ReadAllTextAsync(path);
        var saved = JsonSerializer.Deserialize<NetworkReceipt>(data)!;
        Require(saved.Expected.SequenceEqual(receipt.Expected) && saved.BootId == receipt.BootId && saved.Removed == receipt.Removed &&
            !data.Contains(target.Secret) && !data.Contains(target.SudoPassword) &&
            !Directory.EnumerateFiles(Path.GetDirectoryName(path)!, "*.tmp").Any(), "network receipt atomically replaces previous data");
        string rebooted = Guid.NewGuid().ToString("D");
        Require(saved.Verify(saved.BootId, adapter) == App.Translate("LiveSavedAddressesVerifiedReopenAfter") &&
            saved.Verify(rebooted, adapter) == App.Translate("LiveSavedAddressesVerifiedAfterReboot") &&
            saved.Verify("", adapter) == App.Translate("VerifiedAddressesBootIDUnavailable"),
            "receipt distinguishes pending, completed and unknown reboot");
        foreach (var changed in new[]
        {
            adapter with { Addresses = [] }, adapter with { ConfiguredAddresses = [] },
            adapter with { Addresses = [.. adapter.Addresses, saved.Removed] },
            adapter with { ConfiguredAddresses = [.. adapter.ConfiguredAddresses, saved.Removed] }
        })
            Require(saved.Verify(rebooted, changed) == App.Translate("AddressesDifferFromLastChangeReview"),
                "receipt detects absent expected address or unchanged removed address even after reboot");
    }

    /// <summary>使用仅记录参数的提交回调，验证地址保护、校验、切换和新增修改删除行为。</summary>
    /// <param name="snapshot">模拟服务器的双网卡快照。</param>
    /// <param name="receipt">最近一次变更记录。</param>
    /// <returns>所有异步编辑命令执行完成的任务。</returns>
    static async Task CheckEditorAsync(NetworkSnapshot snapshot, NetworkReceipt receipt)
    {
        var calls = new List<(string Device, string Old, string New)>();
        var receipts = new Dictionary<string, NetworkReceipt> { ["eth0"] = receipt };
        var editor = new NetworkEditorViewModel(snapshot, null, receipts, (model, old, replacement) =>
        {
            calls.Add((model.Selected.Info.Name, old, replacement));
            return Task.CompletedTask;
        });
        var main = editor.Selected;
        var other = editor.Devices.Last();
        Require(main.IsSsh && main.Rows.First().Ssh && main.Rows.Count(row => row.Editable) == 1 &&
            main.Verification == receipt.Verify(snapshot.BootId, main.Info) && !other.Rows.Single().Live &&
            new NetworkEditorViewModel(snapshot, "br0", receipts, (_, _, _) => Task.CompletedTask).Selected.Info.Name == "br0",
            "editor prefers the last adapter or SSH interface and shows saved addresses even when down");
        foreach (var row in main.Rows.Where(row => !row.Editable))
        {
            editor.EditCommand.Execute(row);
            await editor.RemoveCommand.ExecuteAsync(row);
            Require(!editor.Editing && calls.Count == 0, "editor protects SSH, managed, IPv6 and live-only addresses");
        }
        var editable = main.Rows.Single(row => row.Editable);
        editor.EditCommand.Execute(editable);
        Require(editor.Editing && editor.Ip == "192.0.2.11" && editor.Prefix == "24", "editor loads existing static address");
        editor.Ip = snapshot.SshAddress;
        await editor.ApplyCommand.ExecuteAsync(null);
        Require(editor.Error.Length > 0 && calls.Count == 0, "editor blocks conflicting SSH address before submit");
        var previousRows = main.Rows;
        editor.Relocalize();
        Require(ReferenceEquals(editor.Selected, main) && ReferenceEquals(previousRows, main.Rows) &&
            editor.Editing && editor.Ip == snapshot.SshAddress && editor.Prefix == "24" && editor.Error.Length > 0 && calls.Count == 0,
            "language refresh preserves the adapter, pending address and validation without submitting");
        editor.Selected = other;
        editor.AddCommand.Execute(null);
        editor.EditCommand.Execute(editable);
        await editor.RemoveCommand.ExecuteAsync(editable);
        await editor.ApplyCommand.ExecuteAsync(null);
        Require(!editor.Editing && editor.Ip == "" && editor.Prefix == "" && editor.Error == "" && calls.Count == 0,
            "switching adapters clears pending changes and blocks stale rows and read-only edits");
        editor.Selected = main;
        editor.AddCommand.Execute(null);
        editor.Ip = " 192.0.2.22 ";
        await editor.ApplyCommand.ExecuteAsync(null);
        editor.EditCommand.Execute(editable);
        editor.Ip = "192.0.2.23";
        editor.Prefix = " 25 ";
        await editor.ApplyCommand.ExecuteAsync(null);
        editor.CancelCommand.Execute(null);
        await editor.ApplyCommand.ExecuteAsync(null);
        await editor.RemoveCommand.ExecuteAsync(editable);
        Require(calls.SequenceEqual([("eth0", "", "192.0.2.22/24"), ("eth0", "192.0.2.11/24", "192.0.2.23/25"),
            ("eth0", "192.0.2.11/24", "")]), "editor submits only validated add, edit and remove requests in order");
    }
}
