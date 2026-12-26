using System.Text.Json.Nodes;
using Snet.Deploy;

/// <summary>在独立临时目录验证并发配置、导入审核和导出，不连接任何 SSH 端点。</summary>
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
            && review.Rows[1].Allowed == false && review.Rows[2].Allowed == false && !review.Rows[3].Selected,
            "independent package checks, duplicate names, unavailable source and Web SDK");
        review.Rows[1].Selected = true;
        Require(review.Selection().Packages.Single().Id == web.Id && review.Selection().Servers.Count == 0,
            "rejected or unselected packages cannot be imported");
        using var duplicate = new ImportViewModel(new PortableWorkspace([web], []), new PortableWorkspace([sameName], []));
        await duplicate.CheckAsync();
        Require(!duplicate.Completed && !duplicate.Rows.Single().Allowed, "package names checked against existing workspace");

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
}
