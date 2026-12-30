namespace Snet.Deploy;

/// <summary>维护当前项目范围内独立的多选集合，搜索不改变勾选，按会话标识去重。</summary>
internal sealed class MaintenanceTargets : BindNotify
{
    readonly Target[] hosts;
    readonly HashSet<Guid> selected = [];
    readonly Dictionary<Guid, List<MaintenanceNode>> ancestors = [];
    readonly HashSet<string> collapsed = new(StringComparer.Ordinal);
    readonly HashSet<string> searchCollapsed = new(StringComparer.Ordinal);
    Target[] matches;
    string search = "";
    MaintenanceNode[] nodes = [];

    /// <summary>保存主界面项目范围的独立列表，默认不选中任何服务器。</summary>
    /// <param name="servers">本次允许操作的设备。</param>
    internal MaintenanceTargets(IReadOnlyList<Target> servers)
    {
        hosts = servers.DistinctBy(server => server.SessionId).ToArray();
        matches = hosts;
        SelectVisibleCommand = new RelayCommand(() => Select(matches, true));
        ClearCommand = new RelayCommand(() => Select(hosts, false));
        Refresh();
    }

    /// <summary>按主界面顺序输出目标，折叠、分页或筛选不改变批次顺序。</summary>
    internal Target[] Checked => hosts.Where(server => selected.Contains(server.SessionId)).ToArray();

    /// <summary>需额外确认的隐藏设备数。</summary>
    internal int HiddenCount => selected.Count - matches.Count(server => selected.Contains(server.SessionId));

    /// <summary>可见树节点，按层级平铺以使用列表回收。</summary>
    public MaintenanceNode[] Nodes => nodes;

    /// <summary>筛选框支持名称、IP、项目、分组、标签和硬件。</summary>
    public string Search
    {
        get => search;
        set
        {
            if (search == value)
                return;
            search = value ?? "";
            searchCollapsed.Clear();
            matches = string.IsNullOrWhiteSpace(search) ? hosts : hosts.Where(server => ServerGroups.Matches(server, search.Trim())).ToArray();
            Refresh();
            OnPropertyChanged(nameof(Search));
        }
    }

    /// <summary>显示全量和搜索隐藏项数量，防止误操作。</summary>
    public string Selection => Translate($"已选 {selected.Count} / {hosts.Length}", $"Selected {selected.Count} / {hosts.Length}") +
        (HiddenCount > 0 ? Translate($" · 隐藏 {HiddenCount}", $" · {HiddenCount} hidden") : "");

    /// <summary>筛选时只增加匹配设备。</summary>
    public IRelayCommand SelectVisibleCommand { get; }

    /// <summary>清除全部选择，包含筛选隐藏的设备。</summary>
    public IRelayCommand ClearCommand { get; }

    /// <summary>增量选择指定设备集合。</summary>
    /// <param name="items">本次操作的分组或服务器。</param>
    /// <param name="include">选中或移除。</param>
    void Select(Target[] items, bool include)
    {
        Dictionary<MaintenanceNode, int> changes = [];
        foreach (var item in items)
        {
            bool changed = include ? selected.Add(item.SessionId) : selected.Remove(item.SessionId);
            if (changed && ancestors.TryGetValue(item.SessionId, out var branch))
                foreach (var node in branch)
                    changes[node] = changes.GetValueOrDefault(node) + (include ? 1 : -1);
        }
        foreach (var (node, delta) in changes)
            node.Adjust(delta);
        OnPropertyChanged(nameof(Selection));
    }

    /// <summary>在有限层级的项目目录中生成节点，按分组和终端设备排序。</summary>
    void Refresh()
    {
        var rows = new List<MaintenanceNode>();
        ancestors.Clear();
        foreach (var item in matches)
            ancestors.Add(item.SessionId, []);
        var folded = string.IsNullOrWhiteSpace(search) ? collapsed : searchCollapsed;
        var branches = matches.Select(server => (Server: server, Parts: server.GroupPath.Length == 0
            ? new[] { "/" } : server.GroupPath.Split('/', StringSplitOptions.RemoveEmptyEntries))).ToArray();
        foreach (var project in branches.GroupBy(pair => pair.Server.Project, StringComparer.Ordinal).OrderBy(group => group.Key))
        {
            string title = project.Key.Length > 0 ? project.Key : Translate("未指定项目", "No project");
            AddBranch(project.ToArray(), title, project.Key + "\0", 0);
        }
        nodes = rows.ToArray();
        OnPropertyChanged(nameof(Nodes));
        OnPropertyChanged(nameof(Selection));

        void AddBranch((Target Server, string[] Parts)[] branch, string title, string key, int depth)
        {
            Target[] members = branch.Select(pair => pair.Server).ToArray();
            int count = members.Count(server => selected.Contains(server.SessionId));
            bool open = !folded.Contains(key);
            rows.Add(new(title, "", depth, open, count, members.Length,
                new RelayCommand(() => Select(members, members.Any(item => !selected.Contains(item.SessionId)))), new RelayCommand(() =>
                {
                    if (!folded.Remove(key))
                        folded.Add(key);
                    Refresh();
                })));
            foreach (var member in members)
                ancestors[member.SessionId].Add(rows[^1]);
            if (!open)
                return;
            foreach (var group in branch.Where(pair => pair.Parts.Length > depth).GroupBy(pair => pair.Parts[depth], StringComparer.Ordinal).OrderBy(group => group.Key))
                AddBranch(group.ToArray(), group.Key == "/" ? Translate("未分组", "Ungrouped") : group.Key, key + group.Key + "/", depth + 1);
            foreach (var server in branch.Where(pair => pair.Parts.Length == depth).Select(pair => pair.Server))
            {
                string tags = string.Join(" ", server.Tags.Select(tag => "#" + tag));
                string status = server.SshVerified ? Translate("已连接", "Online") : Translate("未连接", "Offline");
                rows.Add(new(server.Name, $"{server.Host}:{server.Port} · {status}  {tags}".TrimEnd(), depth + 1, null,
                    selected.Contains(server.SessionId) ? 1 : 0, 1,
                    new RelayCommand(() => Select([server], !selected.Contains(server.SessionId))), null));
                ancestors[server.SessionId].Add(rows[^1]);
            }
        }
    }

}
