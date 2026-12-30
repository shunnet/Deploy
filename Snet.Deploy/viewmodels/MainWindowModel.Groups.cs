namespace Snet.Deploy;

/// <summary>项目内的服务器树、仅本机的视图偏好以及保留服务器身份的原子分组变更。</summary>
internal sealed partial class MainWindowModel
{
    readonly List<ServerGroupNode> roots = [];
    readonly Dictionary<ServerGroupPath, ServerGroupNode> nodes = [];
    readonly HashSet<ServerGroupPath> collapsedGroups = [];
    static readonly string viewPreferencesFile = Path.Combine(Config.Root, "server-view.json");
    ServerGroupPath[] groupDirectory = [];
    Task<bool> savingServerView = Task.FromResult(true);
    bool pendingServerView;
    bool replacingServerRows;
    ServerGroupNode? editingGroup;
    bool creatingGroup;
    IRelayCommand? toggleGroupsCommand;
    IRelayCommand? cancelGroupCommand;
    IAsyncRelayCommand? applyGroupCommand;

    /// <summary>是否以项目和多级分组显示服务器。</summary>
    public bool TreeMode { get; private set; }

    /// <summary>普通列表保留二十台分页，树形视图使用单层虚拟化代替分页。</summary>
    public bool ListMode => !TreeMode;

    /// <summary>工具栏切换按钮的本地化描述。</summary>
    public string ServerViewTip => TreeMode ? Translate("切换到列表", "Show list") : Translate("按项目和分组查看", "Show projects and groups");

    /// <summary>在原始服务器栏内切换显示方式。</summary>
    public IRelayCommand ToggleGroupsCommand => toggleGroupsCommand ??= new RelayCommand(ToggleGroups);

    /// <summary>服务器列表的虚拟化数据源，在树形模式下包含可见分组标题。</summary>
    public IReadOnlyList<object> ServerEntries { get; private set; } = [];

    /// <summary>按当前展平位置同步选中行。仅设置 SelectedItem 会在加入组标题后保留失效的旧容器索引。</summary>
    public int ServerIndex
    {
        get => !replacingServerRows && ServerEntries is System.Collections.IList entries && SelectedRow is { } row ? entries.IndexOf(row) : -1;
        set
        {
            if (!replacingServerRows && (uint)value < ServerEntries.Count && ServerEntries[value] is ServerRowViewModel row)
                SelectedRow = row;
        }
    }

    /// <summary>独立读取视图偏好，损坏时仍可正常加载服务器和部署包。</summary>
    /// <param name="workspace">已验证的本机工作区。</param>
    /// <returns>视图及折叠状态恢复完成的任务。</returns>
    async Task LoadGroupsAsync(PortableWorkspace workspace)
    {
        groupDirectory = workspace.Groups;
        try
        {
            var settings = await ServerViewPreferences.LoadAsync(viewPreferencesFile, lifetime.Token);
            if (closing)
                return;
            collapsedGroups.UnionWith(settings.Collapsed);
            TreeMode = settings.Tree;
            NotifyGroupMode();
        }
        catch (Exception error) when (!closing)
        {
            Log(Translate("分组偏好加载失败", "Could not load grouping preferences") + " · " + error.Message, "Warn");
        }
    }

    /// <summary>模式和折叠状态只在后台写入，连续操作合并为最后一份快照。</summary>
    void QueueServerView()
    {
        if (preview || readOnly || closing)
            return;
        pendingServerView = true;
        if (savingServerView.IsCompleted)
            savingServerView = SaveServerViewAsync();
    }

    /// <summary>串行化同一工作台的偏好写入，不阻塞折叠或选择设备。</summary>
    /// <returns>最后一次切换和折叠状态成功写入时返回真，失败时保留窗口显示日志。</returns>
    async Task<bool> SaveServerViewAsync()
    {
        bool saved = false;
        while (pendingServerView && !closing)
        {
            pendingServerView = false;
            try
            {
                var view = new ServerViewPreferences(TreeMode, [.. collapsedGroups]);
                await view.SaveAsync(viewPreferencesFile, lifetime.Token);
                saved = true;
            }
            catch (Exception error)
            {
                saved = false;
                if (!closing)
                    Log(Translate("分组偏好保存失败", "Could not save grouping preferences") + " · " + error.Message, "Warn");
            }
        }
        return saved;
    }

    /// <summary>保持当前设备和包不变，返回列表时自动定位其所在页。</summary>
    void ToggleGroups()
    {
        if (loading || closing)
            return;
        TreeMode = !TreeMode;
        if (!TreeMode)
            page = Filter().TakeWhile(item => !ReferenceEquals(item, Current)).Count() / 20;
        NotifyGroupMode();
        RefreshRows();
        QueueServerView();
    }

    /// <summary>同时刷新图标、模式提示和页脚。</summary>
    void NotifyGroupMode()
    {
        OnPropertyChanged(nameof(TreeMode));
        OnPropertyChanged(nameof(ListMode));
        OnPropertyChanged(nameof(ServerViewTip));
    }

    /// <summary>同一个过滤集合只构造一棵树，节点按项目和路径精确匹配。</summary>
    void RebuildGroups()
    {
        EndGroupEdit();
        nodes.Clear();
        roots.Clear();
        if (TreeMode)
        {
            foreach (var row in rows)
                FindGroup(new(row.Server.Project, row.Server.GroupPath == "" ? "/" : row.Server.GroupPath)).Add(row);
            if (string.IsNullOrWhiteSpace(Query))
            {
                var projects = roots.Select(root => root.Location.Project).ToHashSet();
                foreach (var group in groupDirectory)
                    if (projects.Contains(group.Project))
                        FindGroup(group);
            }
            foreach (var node in nodes.Values)
                node.Children.Sort((left, right) => left == right ? 0 : left.Location.Path == "/" ? 1 : right.Location.Path == "/" ? -1 :
                    string.Compare(left.Title, right.Title, StringComparison.CurrentCultureIgnoreCase));
            if (project == "" && string.IsNullOrWhiteSpace(Query))
                collapsedGroups.RemoveWhere(key => !nodes.ContainsKey(key));
        }
        PublishServerEntries();
    }

    /// <summary>从项目根开始补齐缺失节点。搜索期间临时展开匹配路径，不覆盖用户偏好。</summary>
    /// <param name="key">项目内完整节点路径。</param>
    /// <returns>可接收服务器或子组的节点。</returns>
    ServerGroupNode FindGroup(ServerGroupPath key)
    {
        if (nodes.TryGetValue(key, out var existing))
            return existing;
        int slash = key.Path.LastIndexOf('/');
        var parent = key.Path.Length == 0 ? null : FindGroup(key with { Path = slash < 0 ? "" : key.Path[..slash] });
        var node = new ServerGroupNode(key, parent, !string.IsNullOrWhiteSpace(Query) || !collapsedGroups.Contains(key), this);
        nodes.Add(key, node);
        (parent?.Children ?? roots).Add(node);
        return node;
    }

    /// <summary>仅展平当前展开的分组。折叠父组时保留当前 SSH 通道和已选部署包。</summary>
    void PublishServerEntries()
    {
        if (TreeMode)
        {
            var entries = new List<object>(nodes.Count + rows.Count);
            foreach (var root in roots)
                root.AppendTo(entries);
            ServerEntries = entries;
        }
        else
            ServerEntries = rows;
        replacingServerRows = true;
        try
        {
            OnPropertyChanged(nameof(ServerIndex));
            OnPropertyChanged(nameof(ServerEntries));
        }
        finally { replacingServerRows = false; }
        OnPropertyChanged(nameof(ServerIndex));
    }

    /// <summary>折叠或展开本组，过期视图实例不得更改当前树。</summary>
    /// <param name="node">待切换的节点。</param>
    internal void ToggleGroup(ServerGroupNode node)
    {
        if (nodes.GetValueOrDefault(node.Location) != node)
            return;
        node.Toggle();
        if (string.IsNullOrWhiteSpace(Query))
        {
            if (node.Expanded)
                collapsedGroups.Remove(node.Location);
            else
                collapsedGroups.Add(node.Location);
            QueueServerView();
        }
        PublishServerEntries();
    }

    /// <summary>是否正在编辑组路径。</summary>
    public bool GroupEditing => editingGroup != null;

    /// <summary>新增或移动时显示完整项目路径提示。</summary>
    public string GroupPrompt => creatingGroup ? Translate("新建分组", "New group") : Translate("重命名或移动", "Rename or move");

    /// <summary>项目内新的目标路径。</summary>
    public string GroupInput
    {
        get => GetProperty(() => GroupInput) ?? "";
        set => SetProperty(() => GroupInput, value ?? "");
    }

    /// <summary>取消组路径编辑，保留原分组和选择。</summary>
    public IRelayCommand CancelGroupCommand => cancelGroupCommand ??= new RelayCommand(EndGroupEdit);

    /// <summary>校验输入并提交新增或整组移动。</summary>
    public IAsyncRelayCommand ApplyGroupCommand => applyGroupCommand ??= new AsyncRelayCommand(() => RunGuardedAsync(async () =>
    {
        if (editingGroup is { } node)
            await ChangeGroupAsync(node, ServerGroups.Normalize(GroupInput), creatingGroup);
    }));

    /// <summary>在原页脚位置进入路径编辑状态，不增加新的窗口或工具栏。</summary>
    /// <param name="node">已有组或新组的父节点。</param>
    /// <param name="create">新增时预填父路径，否则显示当前完整路径。</param>
    internal void BeginGroupEdit(ServerGroupNode node, bool create)
    {
        if (saving || nodes.GetValueOrDefault(node.Location) != node || !(create ? node.CanCreate : node.CanEdit))
            return;
        editingGroup = node;
        creatingGroup = create;
        GroupInput = node.Location.Path + (create && node.CanEdit ? "/" : "");
        OnPropertyChanged(nameof(GroupPrompt));
        OnPropertyChanged(nameof(GroupEditing));
    }

    /// <summary>编辑结束时恢复服务器统计和分页区域。</summary>
    void EndGroupEdit()
    {
        if (editingGroup == null)
            return;
        editingGroup = null;
        OnPropertyChanged(nameof(GroupEditing));
    }

    /// <summary>确认后移除本组及下级分类，全部设备归到上级，设备与关联包不删除。</summary>
    /// <param name="node">待移除的组。</param>
    /// <returns>取消或保存完成任务。</returns>
    internal Task RemoveGroupAsync(ServerGroupNode node) => RunGuardedAsync(async () =>
    {
        if (!node.CanEdit || !Writable() || nodes.GetValueOrDefault(node.Location) != node)
            return;
        int count = items.Count(server => server.Project == node.Location.Project && ServerGroups.Contains(server.GroupPath, node.Location.Path));
        if (await dialogs.ConfirmAsync(Translate("删除分组", "Delete group"), node.Location.Project + " / " + node.Location.Path +
            Translate($"\n删除分组及子组，保留全部 {count} 台服务器并移到上级。", $"\nDelete this group and its children. Keep all {count} servers in the parent.")))
            await ChangeGroupAsync(node, null, false);
    });

    /// <summary>跨级移动时同时处理折叠、过滤隐藏的服务器和空组，拒绝循环或覆盖同名组。</summary>
    /// <param name="node">源组或新组父节点。</param>
    /// <param name="destination">完整目标路径，空引用表示删除。</param>
    /// <param name="create">是否仅创建新组。</param>
    /// <returns>完成持久化与展示刷新后的任务。</returns>
    async Task ChangeGroupAsync(ServerGroupNode node, string? destination, bool create)
    {
        if (nodes.GetValueOrDefault(node.Location) != node || !(create ? node.CanCreate : node.CanEdit) || !Writable())
            return;
        var source = node.Location;
        if (destination != null)
        {
            if (!create && destination == source.Path)
            {
                EndGroupEdit();
                return;
            }
            if (destination == "" || !create && ServerGroups.Contains(destination, source.Path))
                throw new InvalidDataException(Translate("请输入有效的分组路径，不能移到自身下级。", "Enter a valid group path outside the source subtree."));
            if (groupDirectory.Any(group => group.Project == source.Project && ServerGroups.Contains(group.Path, destination)) ||
                items.Any(item => item.Project == source.Project && ServerGroups.Contains(item.GroupPath, destination)))
                throw new InvalidDataException(Translate("同一项目内已存在此分组。", "This group already exists in the project."));
        }
        var directory = groupDirectory.ToHashSet();
        var changes = new Dictionary<Target, string>(ReferenceEqualityComparer.Instance);
        if (!create)
        {
            foreach (var previous in groupDirectory.Where(key => key.Project == source.Project && ServerGroups.Contains(key.Path, source.Path)))
            {
                directory.Remove(previous);
                if (destination != null)
                    directory.Add(previous with { Path = ServerGroups.Rebase(previous.Path, source.Path, destination) });
            }
            foreach (var server in items.Where(item => item.Project == source.Project && ServerGroups.Contains(item.GroupPath, source.Path)))
                changes.Add(server, ServerGroups.Rebase(server.GroupPath, source.Path, destination));
            if (node.Parent is { CanEdit: true } parent)
                directory.Add(parent.Location);
        }
        if (destination != null)
            directory.Add(source with { Path = destination });
        await PersistGroupsAsync(changes, directory, source.Project, destination);
    }

    /// <summary>只允许移动同一工作台与同一项目的服务器，不暗中变更批量部署范围。</summary>
    /// <param name="row">拖动的设备行。</param>
    /// <param name="node">要放入的分组或项目根。</param>
    /// <returns>仍有效且目标有变化时为真。</returns>
    internal bool CanMoveServer(ServerRowViewModel row, ServerGroupNode node) =>
        !closing && !saving && !readOnly && !preview && batch == null && ServerEntries.Contains(row) && !IsBusy(row.Server) &&
        nodes.GetValueOrDefault(node.Location) == node && row.Server.Project == node.Location.Project &&
        row.Server.GroupPath != (node.CanEdit ? node.Location.Path : "");

    /// <summary>移动一个设备，原组即使变空也保留，放到项目根则移回未分组。</summary>
    /// <param name="row">拖动的服务器行。</param>
    /// <param name="node">目标分组。</param>
    /// <returns>分组与服务器保存完成的任务。</returns>
    internal Task MoveServerAsync(ServerRowViewModel row, ServerGroupNode node) => RunGuardedAsync(async () =>
    {
        if (!CanMoveServer(row, node))
            return;
        var directory = groupDirectory.ToHashSet();
        if (row.Parent is { CanEdit: true } parent)
            directory.Add(parent.Location);
        var changes = new Dictionary<Target, string>(ReferenceEqualityComparer.Instance)
        {
            [row.Server] = node.CanEdit ? node.Location.Path : ""
        };
        await PersistGroupsAsync(changes, directory, row.Server.Project, node.Location.Path);
    });

    /// <summary>先写入独立快照，成功后只替换分组值，保留活动连接、浏览器与部署包状态。</summary>
    /// <param name="changes">以服务器对象身份定位的路径变更。</param>
    /// <param name="directory">更新后的显式目录。</param>
    /// <param name="scope">本次操作所属的项目。</param>
    /// <param name="destination">操作完成后要展开的目标路径。</param>
    /// <returns>保存并刷新后的任务。</returns>
    async Task PersistGroupsAsync(Dictionary<Target, string> changes, HashSet<ServerGroupPath> directory, string scope, string? destination)
    {
        if (closing || batch != null || changes.Keys.Any(IsBusy))
            throw new InvalidOperationException(Translate("服务器忙，请等待任务完成。", "Servers are busy. Wait for these tasks to finish."));
        var nextDirectory = ServerGroups.ValidateDirectory(directory);
        var snapshot = items.Select(server => changes.TryGetValue(server, out var path) ? server with { GroupPath = path } : server).ToList();
        await SaveAsync(snapshot, packages, directory: nextDirectory);
        foreach (var (server, path) in changes)
            server.GroupPath = path;
        groupDirectory = nextDirectory;
        if (destination != null)
            collapsedGroups.RemoveWhere(key => key.Project == scope && (key.Path == "" || ServerGroups.Contains(destination, key.Path)));
        RefreshRows();
        QueueServerView();
    }
}
