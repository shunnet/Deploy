using Snet.Deploy;

/// <summary>验证服务器树的纯数据变更，不连接服务器或改写本机配置。</summary>
internal static class ServerTreeChangeChecks
{
    /// <summary>覆盖项目迁移、未分组命名、新建和移动子树，以及删除时的数据保留。</summary>
    /// <param name="check">测试入口提供的断言方法。</param>
    internal static void Run(Action<bool, string> check)
    {
        var root = new ServerGroupPath("Plant", "");
        var ungrouped = root with { Path = "/" };
        var branch = root with { Path = "Line/A" };
        var empty = root with { Path = "Line/A/Spare" };
        var sibling = root with { Path = "Line/AB" };
        var other = new ServerGroupPath("plant", empty.Path);
        var local = new Target { Project = root.Project, PackageIds = [Guid.NewGuid()] };
        var duplicate = local with { };
        var child = local with { GroupPath = "Line/A/Camera" };
        var neighbor = local with { GroupPath = sibling.Path };
        var unrelated = local with { Project = other.Project };
        Target[] items = [local, duplicate, child, neighbor, unrelated];
        ServerGroupPath[] groups = [empty, other];
        ServerGroupPath[] folded = [root, ungrouped, branch, empty, sibling, other];

        var renamed = ServerTreeChange.Plan(items, groups, folded, root, " Site ", false);
        check(renamed.Changes.Count == 4 && renamed.Changes[local] == new ServerGroupPath("Site", "") &&
            renamed.Changes.ContainsKey(duplicate) && !renamed.Changes.ContainsKey(local with { }) &&
            renamed.Changes[child] == new ServerGroupPath("Site", child.GroupPath) && !renamed.Changes.ContainsKey(unrelated) &&
            renamed.Directory.SequenceEqual([empty with { Project = "Site" }, other]) &&
            renamed.Collapsed.SequenceEqual(folded.Select(node => node == other ? node : node with { Project = "Site" })),
            "project rename moves hidden members by identity, empty groups and collapsed branches");

        string title = ServerTreeChange.DetachedProject(items, groups);
        var occupied = new ServerGroupPath(title + " (2)", "Archive");
        Target[] all = [.. items, local with { Project = title }];
        var detached = ServerTreeChange.Plan(all, [.. groups, occupied], folded, root, null, false);
        string expected = title + " (3)";
        check(detached.Changes.Count == 4 && detached.Changes[child] == new ServerGroupPath(expected, child.GroupPath) &&
            detached.Directory.Contains(empty with { Project = expected }) && detached.Directory.Contains(occupied) &&
            detached.Collapsed.Contains(ungrouped with { Project = expected }) && local.Project == root.Project &&
            local.PackageIds.Length == 1 && child.GroupPath == "Line/A/Camera",
            "deleting a project preserves server paths and never merges with an existing project or empty directory");

        var named = ServerTreeChange.Plan(items, groups, folded, ungrouped, " First ", false);
        var first = root with { Path = "First" };
        check(named.Changes.Count == 2 && named.Changes[local] == first && named.Changes[duplicate] == first &&
            named.Directory.Contains(first) && named.Collapsed.Contains(first) && !named.Collapsed.Contains(ungrouped),
            "naming ungrouped servers moves only members without a group in the chosen project");

        var created = ServerTreeChange.Plan(items, groups, folded, branch, "Line / A / New", true);
        check(created.Changes.Count == 0 && created.Directory.Contains(root with { Path = "Line/A/New" }) &&
            created.Collapsed.ToHashSet().SetEquals([ungrouped, empty, sibling, other]),
            "creating a subgroup reveals its ancestors without changing server membership");
        var parent = root with { Path = "Line" };
        var replaced = ServerTreeChange.Plan(items, groups, [root, parent, branch, empty, new("Plant", "Line/B/Stale")], branch, "Line/B", false);
        check(replaced.Collapsed.ToHashSet().SetEquals([root, parent, new("Plant", "Line/B"), new("Plant", "Line/B/Spare")]),
            "renaming a filtered branch preserves folded ancestors and discards stale destination preferences");
        var moved = ServerTreeChange.Plan(items, groups, folded, branch, "Area/X", false);
        check(moved.Changes.Count == 1 && moved.Changes[child].Path == "Area/X/Camera" &&
            moved.Directory.Contains(parent) && moved.Directory.Contains(root with { Path = "Area/X/Spare" }) &&
            moved.Collapsed.ToHashSet().SetEquals([ungrouped, new("Plant", "Area/X"), new("Plant", "Area/X/Spare"), sibling, other]),
            "moving an implicit parent preserves empty descendants, sibling boundaries and collapsed state");
        var removed = ServerTreeChange.Plan(items, groups, folded, branch, null, false);
        var top = ServerTreeChange.Plan(items, groups, folded, parent, null, false);
        check(removed.Changes.Count == 1 && removed.Changes[child].Path == "Line" && !removed.Directory.Contains(empty) &&
            removed.Collapsed.ToHashSet().SetEquals([root, ungrouped, sibling, other]) &&
            top.Changes.Count == 2 && top.Changes.Values.All(path => path.Path == "") && top.Directory.SequenceEqual([other]),
            "deleting a branch returns all nested servers to its parent or to ungrouped at the root");
        var noChange = ServerTreeChange.Plan(items, groups, folded, branch, " Line / A ", false);
        check(noChange.Changes.Count == 0 && noChange.Directory.SequenceEqual(groups) && noChange.Collapsed.SequenceEqual(folded),
            "unchanged names keep the original directory and collapsed state");

        check(new[] { "", " ", ".", "..", "A/B", "A\\B", "A\t", "plant", occupied.Project }
            .All(name => Rejected(() => ServerTreeChange.Plan(items, [.. groups, occupied], folded, root, name, false))),
            "invalid and occupied project names are rejected even for empty projects");
        check(new string?[] { null, "", "A/B", "Line", "未分组", "Ungrouped" }
            .All(name => Rejected(() => ServerTreeChange.Plan(items, groups, folded, ungrouped, name, false))) &&
            Rejected(() => ServerTreeChange.Plan(items, groups, folded, ungrouped, "New", true)),
            "ungrouped requires a new single-level name and cannot be deleted or used as a parent");
        check(new[] { " ", "Line", "Line/A/Nested", "Line/AB", "Invalid//Node", "1/2/3/4/5/6/7/8" }
            .All(name => Rejected(() => ServerTreeChange.Plan(items, groups, folded, branch, name, false))) &&
            Rejected(() => ServerTreeChange.Plan(items, groups, folded, branch, empty.Path, true)) &&
            Rejected(() => ServerTreeChange.Plan(items, groups, folded, branch, "Other/Child", true)) &&
            Rejected(() => ServerTreeChange.Plan(items, groups, folded, root with { Path = "Missing" }, null, false)),
            "reject stale sources, occupied groups, cycles, creation outside the parent and excessive descendant depth");
        var full = Enumerable.Range(1, 2000).Select(index => root with { Path = $"G{index}" }).ToArray();
        check(Rejected(() => ServerTreeChange.Plan(items, full, [], root, "Extra", true)) &&
            local.GroupPath == "" && child.GroupPath == "Line/A/Camera" && groups.SequenceEqual([empty, other]),
            "directory limits apply before saving and failed plans do not mutate the workspace");
    }

    /// <summary>只接受明确的数据校验异常，其他异常直接向测试入口报告。</summary>
    /// <param name="action">预期被拒绝的树节点操作。</param>
    /// <returns>操作因输入或目录校验被拒绝时返回真。</returns>
    static bool Rejected(Action action)
    {
        try { action(); }
        catch (InvalidDataException) { return true; }
        return false;
    }
}
