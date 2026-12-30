using System.Text.Json.Nodes;
using Snet.Deploy;

/// <summary>隔离验证逻辑分组、标签、交换清单及树形视图偏好，无网络访问。</summary>
internal static class GroupChecks
{
    /// <summary>验证独立场景。</summary>
    /// <param name="condition">场景的断言结果。</param>
    /// <param name="name">测试名称。</param>
    static void Require(bool condition, string name)
    {
        if (!condition)
            throw new InvalidOperationException(name);
        Console.WriteLine("OK " + name);
    }

    /// <summary>检查无效路径或标签是否明确拒绝。</summary>
    /// <param name="check">预期抛出数据异常的检查。</param>
    /// <returns>仅数据校验异常视为正确拒绝。</returns>
    static bool Rejected(Action check)
    {
        try { check(); }
        catch (InvalidDataException) { return true; }
        return false;
    }

    /// <summary>以临时配置和虚拟硬件信息验证分组功能及旧版兼容性。</summary>
    /// <param name="root">测试进程独占的临时目录。</param>
    /// <param name="server">测试主机模板。</param>
    /// <returns>所有本机持久化、导入和过滤回归完成的任务。</returns>
    public static async Task RunAsync(string root, Target server)
    {
        CheckLocations();
        var equipment = server with
        {
            GroupPath = ServerGroups.Normalize(" Line 1 / 检测 "),
            Tags = ServerGroups.ParseTags("夜班, A ，a , spare , , ")
        };
        Require(equipment.GroupPath == "Line 1/检测" && equipment.Tags.SequenceEqual(["夜班", "A", "spare"]),
            "server group and label normalization");
        Require(new[] { "/", "Line//A", "A/../B", "A/.","A/B/C/D/E/F/G/H/I", "a\tb", new string('a', 61) }
            .All(path => Rejected(() => ServerGroups.Normalize(path))) &&
            Rejected(() => ServerGroups.Validate(equipment with { Tags = [null!] })) &&
            Rejected(() => ServerGroups.Validate(equipment with { Tags = [new string('x', 41)] })) &&
            Rejected(() => ServerGroups.Validate(equipment with { Tags = [.. Enumerable.Range(1, 25).Select(number => number.ToString())] })),
            "invalid group paths, excessive labels and null tag blocked");
        Require(ServerGroups.Rebase("A/B/C", "A/B", "X/Y") == "X/Y/C" &&
            ServerGroups.Rebase("A/BC", "A/B", "X/Y") == "A/BC" &&
            ServerGroups.Rebase("A/B/C", "A/B", null) == "A" && ServerGroups.Rebase("A/B", "A", null) == "" &&
            Rejected(() => ServerGroups.Rebase("A/B", "A", "A/B/C/D/E/F/G/H")),
            "recursive rename, sibling boundary, delete to parent and depth limit");
        var profile = PackageProfile.From(equipment, "Monitor");
        equipment.PackageIds = [profile.Id];
        var linked = profile.Bind(equipment);
        Require(profile.Settings.GroupPath == "" && profile.Settings.Tags.Length == 0 &&
            linked.GroupPath == equipment.GroupPath && linked.Tags.SequenceEqual(equipment.Tags) && linked.Tags != equipment.Tags,
            "switching packages retains independent server groups");
        linked.Snapshot = new HostSnapshot("demo", "Ubuntu 24.04", "6.8", "x86_64", "EPYC 12", 4, 8, null,
            new Sample(0, 4, 32, "2 / 10 GiB", [new Card("NVIDIA A4000", 2, 1, 16, "40")], DateTime.Now));
        Require(new[] { "#gpu", "a4000", "epyc", "#夜班", "检测", "line 1", "demo", "127.0.", "SpAr" }
            .All(term => ServerGroups.Matches(linked, term)) && !ServerGroups.Matches(linked, "#spa"),
            "server search includes groups, exact tags and cached hardware");
        var empty = new ServerGroupPath(equipment.Project, "Line 2/备用");
        var manifest = Config.ExportWorkspace(new PortableWorkspace([profile], [linked]) { Groups = [empty] });
        var parsed = Config.ParseWorkspace(manifest);
        Require(parsed.Groups.SequenceEqual([empty]) && parsed.Servers.Single().GroupPath == equipment.GroupPath &&
            parsed.Servers[0].Tags.SequenceEqual(equipment.Tags) && !manifest.Contains("NVIDIA") && !manifest.Contains("secret-"),
            "group exchange excludes session data and credentials");
        var legacy = JsonNode.Parse(manifest)!.AsObject();
        legacy.Remove("Groups");
        var row = legacy["Servers"]![0]!.AsObject();
        row.Remove("GroupPath");
        row.Remove("Tags");
        var old = Config.ParseWorkspace(legacy.ToJsonString());
        Require(old.Groups.Length == 0 && old.Servers[0].GroupPath == "" && old.Servers[0].Tags.Length == 0,
            "legacy ungrouped manifest preserved");
        var invalid = row.DeepClone();
        invalid["GroupPath"] = "../test";
        legacy["Servers"]!.AsArray().Add(invalid);
        var isolated = Config.ParseWorkspace(legacy.ToJsonString());
        Require(isolated.Issues.Count == 1 && isolated.Servers.Count == 1, "invalid server group isolated on import");
        string local = Path.Combine(root, "groups", "servers.json");
        var store = new WorkspaceStore(local);
        store.Load();
        await store.SaveAsync([equipment], [profile], CancellationToken.None, [empty]);
        await store.SaveAsync([equipment with { Name = "updated" }], [profile], CancellationToken.None);
        var reloaded = store.Load();
        Require(reloaded.Groups.SequenceEqual([empty]) && reloaded.Servers.Single().Tags.SequenceEqual(equipment.Tags)
            && reloaded.Servers[0].GroupPath == equipment.GroupPath, "group directory and labels survive ordinary workspace saves");
        var viewPath = Path.Combine(root, "groups", "server-view.json");
        var initial = await ServerViewPreferences.LoadAsync(viewPath, CancellationToken.None);
        Require(!initial.Tree && initial.Collapsed.Length == 0, "first run uses flat server list");
        var view = new ServerViewPreferences(true, [empty]);
        await view.SaveAsync(viewPath, CancellationToken.None);
        try { await new ServerViewPreferences(false, []).SaveAsync(viewPath, new CancellationToken(true)); }
        catch (OperationCanceledException) { }
        var restored = await ServerViewPreferences.LoadAsync(viewPath, CancellationToken.None);
        Require(restored.Tree && restored.Collapsed.SequenceEqual([empty]), "tree preference and expansion roundtrip after cancelled write");
        await (restored with { Tree = false }).SaveAsync(viewPath, CancellationToken.None);
        var flat = await ServerViewPreferences.LoadAsync(viewPath, CancellationToken.None);
        Require(!flat.Tree && flat.Collapsed.SequenceEqual([empty]), "switching back to the list preserves collapsed server groups");
    }

    /// <summary>编辑器允许自由填写，并按真实项目名隔离目录、空组和每个项目的临时选择。</summary>
    static void CheckLocations()
    {
        var source = new Target { Project = "Plant", GroupPath = "Line/Workstation/Camera" };
        var editor = new ConnectionSettings(source, [new("Plant", "Line/Workstation/Camera"), new("Plant", "Spare"),
            new("plant", "Transport"), new("Other", ""), new("Blank", "Empty/Child"), new("", "")]);
        Require(editor.Projects.SequenceEqual(["Blank", "Other", "Plant", "plant"]) &&
            editor.GroupPaths.SequenceEqual(["Line", "Line/Workstation", "Line/Workstation/Camera", "Spare"]),
            "Editable choices include projects without groups, empty groups and distinct parents");
        editor.Project = "plant";
        Require(editor.GroupPath == "" && editor.GroupPaths.SequenceEqual(["Transport"]),
            "Group choices are isolated by exact project name");
        editor.GroupPath = "临时 / 新分组";
        editor.Project = "Blank";
        Require(editor.GroupPath == "" && editor.GroupPaths.SequenceEqual(["Empty", "Empty/Child"]),
            "Explicit empty directories are selectable");
        editor.Project = " plant ";
        var applied = editor.Apply(new Target());
        Require(applied.Project == "plant" && applied.GroupPath == "临时/新分组" && source.Project == "Plant" &&
            source.GroupPath == "Line/Workstation/Camera", "Switching projects restores an unsaved draft without changing the source");
        editor.GroupPath = "";
        editor.Project = "Plant";
        editor.Project = "plant";
        Require(editor.GroupPath == "", "Clearing a group survives project changes");
        var first = new ConnectionSettings(new Target());
        first.Project = "首次录入";
        first.GroupPath = "站点/相机";
        Require(first.Projects.Length == 0 && first.GroupPaths.Length == 0 && first.Apply(new Target()).GroupPath == "站点/相机",
            "First server accepts a new project and nested path with no suggestions");
        first.GroupPath = "Bad//Path";
        Require(Rejected(() => first.Apply(new Target())), "Typed paths use the same validation as the group tree");
    }
}
