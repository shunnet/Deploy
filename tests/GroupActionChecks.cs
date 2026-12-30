using Snet.Deploy;

/// <summary>验证树节点新增服务器的默认值与运维范围，不访问网络或真实配置。</summary>
internal static class GroupActionChecks
{
    /// <summary>检查空项目、普通分组、同名分支和虚拟未分组之间的边界。</summary>
    /// <param name="server">测试进程提供的本地设备模板。</param>
    public static void Run(Target server)
    {
        var root = new ServerGroupPath(server.Project, "");
        var ungrouped = root with { Path = "/" };
        var branch = root with { Path = "一线/检测" };
        var empty = new ServerGroupPath("新项目", "生产/备用");
        var editor = new ServerEditorViewModel(null, false, [], _ => Task.CompletedTask, () => null,
            locations: [root, branch, empty]);
        var connection = editor.Connection;
        MainWindowModel.PrefillServerGroup(connection, empty);
        if (connection.Project != empty.Project || connection.GroupPath != empty.Path ||
            !connection.Projects.Contains(empty.Project) || !connection.GroupPaths.Contains(empty.Path) ||
            connection.Secret != "" || connection.SudoPassword != "" || editor.TestCommand.CanExecute(null))
            throw new InvalidOperationException("Group server creation must only prefill the selected location");
        foreach (var location in new[] { root, ungrouped })
        {
            MainWindowModel.PrefillServerGroup(connection, branch);
            MainWindowModel.PrefillServerGroup(connection, location);
            if (connection.Project != root.Project || connection.GroupPath != "")
                throw new InvalidOperationException("Virtual paths must not be saved in the new server");
        }
        Console.WriteLine("OK new server group defaults and preview isolation");

        var child = server with { SessionId = Guid.NewGuid(), GroupPath = branch.Path + "/A", Name = "Child" };
        var direct = server with { SessionId = Guid.NewGuid(), GroupPath = branch.Path };
        var sibling = server with { SessionId = Guid.NewGuid(), GroupPath = branch.Path + "B" };
        var other = server with { SessionId = Guid.NewGuid(), GroupPath = branch.Path, Project = server.Project.ToUpperInvariant() + "2" };
        Target[] all = [server, child, sibling, other, direct];
        CheckScope(all, root, [server, child, sibling, direct]);
        CheckScope(all, ungrouped, [server]);
        CheckScope(all, branch, [child, direct]);
        CheckScope(all, empty, []);
        Console.WriteLine("OK group maintenance scope, nested members, no automatic selection");
    }

    /// <summary>按原始设备顺序核对范围，只有显式点击全选才会生成目标清单。</summary>
    /// <param name="all">完整设备快照。</param>
    /// <param name="location">触发动作的项目或分组。</param>
    /// <param name="expected">预期可以勾选的设备。</param>
    static void CheckScope(Target[] all, ServerGroupPath location, Target[] expected)
    {
        var targets = new MaintenanceTargets(all.Where(host => MainWindowModel.InMaintenanceGroup(host, location)).ToArray());
        if (targets.Checked.Length != 0)
            throw new InvalidOperationException("Group maintenance preselected devices");
        targets.SelectVisibleCommand.Execute(null);
        if (!targets.Checked.SequenceEqual(expected, ReferenceEqualityComparer.Instance))
            throw new InvalidOperationException("Unexpected maintenance scope " + location);
    }
}
