using System.Text.Json.Nodes;
using Snet.Deploy;

/// <summary>在独立临时目录验证并发配置、导入审核和导出，仅使用本机回环模拟断开的连接。</summary>
internal static class WorkspaceChecks
{
    /// <summary>验证断言并将结果写入回归日志。</summary>
    /// <param name="condition">必须满足的条件。</param>
    /// <param name="label">回归场景。</param>
    static void Require(bool condition, string label)
    {
        if (!condition)
            throw new InvalidOperationException(label);
        Console.WriteLine("OK " + label);
    }

    /// <summary>检查两份独立工作区的写入隔离、审核与清单往返。</summary>
    /// <param name="root">测试进程创建并最终清理的临时目录。</param>
    /// <param name="server">仅使用测试凭据的服务器样例。</param>
    /// <returns>所有离线配置回归完成的任务。</returns>
    public static async Task RunAsync(string root, Target server)
    {
        var path = Path.Combine(root, "sessions", "servers.json");
        var first = new WorkspaceStore(path);
        var stale = new WorkspaceStore(path);
        first.Load();
        stale.Load();
        var profile = PackageProfile.From(server, "Web");
        var linked = server with { PackageIds = [profile.Id] };
        await first.SaveAsync([linked], [profile], CancellationToken.None);
        bool rejected = false;
        try { await stale.SaveAsync([], [], CancellationToken.None); }
        catch (InvalidOperationException) { rejected = true; }
        Require(rejected && stale.Load().Servers.Single().Secret == server.Secret, "stale workspace cannot overwrite another instance");
        var old = await File.ReadAllTextAsync(path);
        await first.SaveAsync([linked with { Name = "updated" }], [profile], CancellationToken.None);
        Require(await File.ReadAllTextAsync(path + ".bak") == old, "workspace backups preserve previous encrypted contents");
        rejected = false;
        try { await stale.SaveAsync([], [], CancellationToken.None); }
        catch (InvalidOperationException) { rejected = true; }
        Require(rejected && stale.Load().Servers.Single().Name == "updated", "stale updates rejected after first load");
        try { await first.SaveAsync([], [], new CancellationToken(true)); }
        catch (OperationCanceledException) { }
        Require(first.Load().Servers.Count == 1 && !File.Exists(path + ".lock"), "cancelled configuration keeps original data and releases lock");

        var transfer = Path.Combine(root, "exchange.json");
        var workspace = new PortableWorkspace([profile], [linked]);
        await Config.WriteExportAsync(transfer, workspace, CancellationToken.None);
        var text = await File.ReadAllTextAsync(transfer);
        Require(Config.HasStartupValues(workspace) && !text.Contains("secret-") && Config.ParseWorkspace(text).Servers.Single().Pin == "",
            "startup field export warning and no SSH secrets");
        try { await Config.WriteExportAsync(transfer, new([], []), new CancellationToken(true)); }
        catch (OperationCanceledException) { }
        Require(await File.ReadAllTextAsync(transfer) == text, "cancelled export keeps original file");

        var document = JsonNode.Parse(text)!;
        document["Packages"]!.AsArray().Add(null);
        document["Servers"]!.AsArray().Add(new JsonObject { ["Port"] = "bad" });
        document["Servers"]!.AsArray().Add(new JsonObject { ["PackageIds"] = new JsonArray(Guid.NewGuid()) });
        var parsed = Config.ParseWorkspace(document.ToJsonString());
        Require(parsed.Issues.Count == 3 && parsed.Servers.Count == 1 && parsed.Packages.Count == 1, "malformed rows isolated from valid import items");

        var demo = Path.Combine(root, "sessions", "Web.csproj");
        await File.WriteAllTextAsync(demo, "<Project Sdk=\"Microsoft.NET.Sdk.Web\"/>");
        var web = PackageProfile.From(server with { Source = demo }, "Web");
        var invalid = PackageProfile.From(server with { Source = demo, Service = "bad;unit" }, "Invalid");
        var sameName = PackageProfile.From(server with { Source = demo }, "web");
        var missing = PackageProfile.From(server with { Source = demo + ".missing.csproj" }, "Missing");
        var catalog = new PortableWorkspace([web, invalid, sameName, missing], []);
        using var review = new ImportViewModel(catalog, new PortableWorkspace([], []));
        await review.CheckAsync();
        Require(review.Completed && review.Rows.Count == 4 && review.Rows[0].Report.Contains("ASP.NET Core")
            && !review.Rows[0].MissingSource && !review.Rows[1].Allowed && !review.Rows[2].Allowed,
            "independent package checks, duplicate names and Web SDK");
        Require(review.Rows[3] is { Allowed: true, Selected: true, MissingSource: true }
            && review.Rows[3].Report.Contains(missing.Settings.Source)
            && review.Selection().Packages.Select(package => package.Id).SequenceEqual([web.Id, missing.Id]),
            "missing project path warns but keeps the original package selected");
        review.Rows[1].Selected = true;
        review.Rows[3].Selected = false;
        Require(review.Selection().Packages.Single().Id == web.Id && review.Selection().Servers.Count == 0,
            "rejected or unselected packages cannot be imported");
        using var duplicate = new ImportViewModel(new PortableWorkspace([web], []), new PortableWorkspace([sameName], []));
        await duplicate.CheckAsync();
        Require(!duplicate.Completed && !duplicate.Rows.Single().Allowed, "package names checked against existing workspace");
        await CheckMissingSourcesAsync(root, server, web);
        await CheckServerOverridesAsync(root, server);

        var conflict = PackageProfile.From(server with { Service = "next", Folder = server.Folder + "/nested", ListenUrl = "" }, "Nested");
        var incoming = new PortableWorkspace([profile, conflict],
            [linked with { PackageIds = [profile.Id, conflict.Id] }, linked, linked with { PackageIds = [conflict.Id] }]);
        var plan = new ImportPlan(incoming, [], [], CancellationToken.None);
        Require(plan.Rows.Count == 3 && plan.Rows[0].Error != "" && plan.Rows[1].Error == "" && plan.Rows[2].Error != "",
            "failed multi-package row reserves no host resources");
        var thousand = Enumerable.Range(1, 1000).Select(index => linked with { Host = $"host-{index}" }).ToList();
        var large = new ImportPlan(new PortableWorkspace([profile], thousand), [], [], CancellationToken.None);
        Require(large.Rows.Count == 1000 && large.Rows.All(row => row.Error == ""), "indexed import plan for 1000 hosts without connecting");
    }

    /// <summary>验证换机后的路径丢失可保留设置与多包顺序，未核对的服务器仍须手动选择。</summary>
    /// <param name="root">本轮测试独占目录。</param>
    /// <param name="server">带有示例发布配置的服务器。</param>
    /// <param name="web">具有可读项目文件的独立部署包。</param>
    /// <returns>导入、保存及重新加载检查。</returns>
    static async Task CheckMissingSourcesAsync(string root, Target server, PackageProfile web)
    {
        string source = Path.Combine(root, "missing", "App.zip");
        var zip = PackageProfile.From(server with
        {
            Source = source, Service = "zip-worker", Folder = "/opt/snet/zip-worker", ReleaseVersion = "2.3.4",
            ListenUrl = "http://127.0.0.1:9080", EnvironmentLines = "MODE=demo"
        }, "Worker");
        string damaged = Path.Combine(root, "damaged.zip");
        await File.WriteAllTextAsync(damaged, "broken");
        var broken = PackageProfile.From(server with { Source = damaged }, "Broken");
        var relative = PackageProfile.From(server with { Source = "relative.zip" }, "Relative");
        using var standalone = new ImportViewModel(new PortableWorkspace([zip, broken, relative], []), new PortableWorkspace([], []));
        await standalone.CheckAsync();
        Require(standalone.Rows[0] is { MissingSource: true, Selected: true }
            && standalone.Rows[1] is { MissingSource: false, Selected: false } && !standalone.Rows[2].Allowed
            && standalone.Selection().Packages.Single().Id == zip.Id, "missing ZIP differs from corrupted ZIP and invalid relative path");

        using var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        listener.Start();
        var endpoint = (System.Net.IPEndPoint)listener.LocalEndpoint;
        var offline = server with { Host = endpoint.Address.ToString(), Port = endpoint.Port, PackageIds = [zip.Id, web.Id] };
        var custom = new PackageOverride { ListenPort = 9081, Service = "custom-worker", EnvironmentLines = "MODE=private-demo" };
        offline.PackageOverrides = offline.PackageOverrides.Add(zip.Id, custom);
        var incoming = Config.ParseWorkspace(Config.ExportWorkspace(new PortableWorkspace([web, zip], [offline])));
        using var review = new ImportViewModel(incoming, new PortableWorkspace([], []));
        var checking = review.CheckAsync();
        using (var socket = await listener.AcceptTcpClientAsync(deadline.Token))
            socket.Close();
        await checking.WaitAsync(deadline.Token);
        var row = review.Rows.Single();
        Require(review.Completed && row is { MissingSource: true, Allowed: true, Selected: false }
            && row.Report.Contains(source) && row.Report.Contains(web.Name) && review.Selection().Servers.Count == 0,
            "a missing source never auto-selects an unverified server or hides the other package");
        Require(row.Report.Contains("custom-worker.service") && row.Report.Contains("127.0.0.1:9081")
            && !row.Report.Contains("private-demo"), "override review shows the effective service and endpoint but no environment values");
        row.Selected = true;
        var selected = review.Selection();
        var store = new WorkspaceStore(Path.Combine(root, "imported", "servers.json"));
        store.Load();
        await store.SaveAsync(selected.Servers, selected.Packages, CancellationToken.None);
        var restored = store.Load();
        var host = restored.Servers.Single();
        var packages = PackageCatalog.Resolve(host, restored.Packages);
        Require(!host.Approved && host.Pin == "" && host.Secret == "" && host.Key == "" && host.SudoPassword == ""
            && host.PackageIds.SequenceEqual(incoming.Servers.Single().PackageIds)
            && packages.Length == 2 && packages[0].Name == zip.Name && packages[1].Name == web.Name
            && packages[0].Settings.Source == source && packages[0].Settings.Service == zip.Settings.Service
            && packages[0].Settings.Folder == zip.Settings.Folder && packages[0].Settings.ReleaseVersion == zip.Settings.ReleaseVersion
            && packages[0].Settings.ListenUrl == zip.Settings.ListenUrl && packages[0].Settings.EnvironmentLines == zip.Settings.EnvironmentLines,
            "manual import keeps missing ZIP settings and binding order across restart without granting SSH trust");
        Require(host.PackageOverrides[packages[0].Id] == custom && host.Service == custom.Service &&
            host.ListenUrl == "http://127.0.0.1:9081" && host.EnvironmentLines == custom.EnvironmentLines,
            "missing ZIP retains its remapped server override after import and restart");
    }

    /// <summary>验证非当前包的覆盖项、明文导出警告、旧格式兼容性及导入异常隔离。</summary>
    /// <param name="root">测试专用目录。</param>
    /// <param name="server">仅带测试口令的本机样例。</param>
    /// <returns>导出、重新导入与本机保存回归任务。</returns>
    static async Task CheckServerOverridesAsync(string root, Target server)
    {
        var clean = server with { Arguments = "", EnvironmentLines = "" };
        var web = PackageProfile.From(clean, "Portal");
        var worker = PackageProfile.From(clean with { Service = "worker", Folder = "/opt/snet/worker", ListenUrl = "http://0.0.0.0:7100" }, "Agent");
        var linked = clean with { PackageIds = [web.Id, worker.Id] };
        var custom = new PackageOverride { ListenPort = 7200, Arguments = "--mode sample", Enable = false, HealthUrl = "" };
        var edited = linked with { PackageOverrides = linked.PackageOverrides.Add(worker.Id, custom) };
        var other = linked with { Host = "second-host" };
        var workspace = new PortableWorkspace([worker, web], [edited, other]);
        Require(!Config.HasStartupValues(new([worker, web], [linked, other])) && Config.HasStartupValues(workspace),
            "non-active package arguments trigger export warning only when present");
        var path = Path.Combine(root, "override-exchange.json");
        await Config.WriteExportAsync(path, workspace, CancellationToken.None);
        var text = await File.ReadAllTextAsync(path);
        var imported = Config.ParseWorkspace(text);
        var target = imported.Servers[0];
        var profiles = PackageCatalog.Resolve(target, imported.Packages);
        Require(!text.Contains("secret-") && target.PackageOverrides.Count == 1 && !target.PackageOverrides.ContainsKey(worker.Id)
            && profiles[0].Name == web.Name && profiles[1].Name == worker.Name && target.PackageOverrides[profiles[1].Id] == custom
            && profiles[1].Bind(target).ListenUrl == "http://0.0.0.0:7200" && profiles[1].Bind(imported.Servers[1]).ListenUrl == worker.Settings.ListenUrl,
            "portable overrides follow remapped IDs independently of catalog order and other hosts");

        var store = new WorkspaceStore(Path.Combine(root, "overrides", "servers.json"));
        store.Load();
        await store.SaveAsync(workspace.Servers, workspace.Packages, CancellationToken.None);
        var saved = store.Load();
        Require(saved.Servers[0].PackageOverrides[worker.Id] == custom && saved.Servers[0].Secret == server.Secret &&
            saved.Servers[1].PackageOverrides.IsEmpty && saved.Packages.All(p => p.Settings.PackageOverrides.IsEmpty),
            "local overrides preserve explicit false, empty values and protected credentials without leaking to shared profiles");

        var document = JsonNode.Parse(text)!;
        var rows = document["Servers"]!.AsArray();
        rows[1]!.AsObject().Remove("PackageOverrides");
        foreach (var node in new JsonNode?[]
        {
            new JsonObject { [Guid.NewGuid().ToString()] = new JsonObject { ["ListenPort"] = 7201 } },
            new JsonObject { [worker.Id.ToString()] = null },
            new JsonObject { [worker.Id.ToString()] = new JsonObject() },
            new JsonObject { [worker.Id.ToString()] = new JsonObject { ["ListenPort"] = "bad" } },
            null
        })
        {
            var malformed = rows[0]!.DeepClone();
            malformed["PackageOverrides"] = node;
            rows.Add(malformed);
        }
        var isolated = Config.ParseWorkspace(document.ToJsonString());
        Require(isolated.Issues.Count == 5 && isolated.Servers.Count == 2 && isolated.Servers[1].PackageOverrides.IsEmpty,
            "malformed or orphan overrides cannot affect other rows or older manifests without overrides");
        var conflicting = edited with { PackageOverrides = edited.PackageOverrides.SetItem(worker.Id, custom with { ListenPort = 7000 }) };
        var plan = new ImportPlan(new([web, worker], [conflicting, edited]), [], [], CancellationToken.None);
        Require(plan.Rows[0].Error != "" && plan.Rows[1].Error == "", "conflicting effective endpoints block only the affected server before SSH");
    }
}
