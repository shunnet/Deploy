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
    bool replacingProjects;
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
        if (!IsActiveGroupNode(node))
            return;
        EndGroupEdit();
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

    /// <summary>只有创建与移动使用页脚路径编辑器。</summary>
    public bool GroupEditing => editingGroup is { IsRenaming: false };

    /// <summary>是否正在标题处输入名称。</summary>
    public bool EditingName => editingGroup is { IsRenaming: true };

    /// <summary>就地编辑时提示完整范围或校验失败原因。</summary>
    public string GroupFeedback
    {
        get => GetProperty(() => GroupFeedback) ?? "";
        private set => SetProperty(() => GroupFeedback, value);
    }

    /// <summary>新增或移动时显示完整项目路径提示。</summary>
    public string GroupPrompt => creatingGroup ? Translate("新建分组", "New group") : Translate("移动分组", "Move group");

    /// <summary>项目内新的目标路径。</summary>
    public string GroupInput
    {
        get => GetProperty(() => GroupInput) ?? "";
        set => SetProperty(() => GroupInput, value ?? "");
    }

    /// <summary>取消组路径编辑，保留原分组和选择。</summary>
    public IRelayCommand CancelGroupCommand => cancelGroupCommand ??= new RelayCommand(() =>
    {
        if (!saving)
            EndGroupEdit();
    });

    /// <summary>校验输入并提交新建、改名或移动，出错时保留当前输入。</summary>
    public IAsyncRelayCommand ApplyGroupCommand => applyGroupCommand ??= new AsyncRelayCommand(() => RunGuardedAsync(async () =>
    {
        if (editingGroup is not { } node || !IsActiveGroupNode(node) || !Writable())
            return;
        try
        {
            var destination = node.IsRenaming ? RenameDestination(node) : ServerGroups.Normalize(GroupInput);
            if (!creatingGroup && destination == (node.Parent == null ? node.Location.Project : node.Location.Path))
            {
                EndGroupEdit();
                return;
            }
            var change = ServerTreeChange.Plan(items, groupDirectory, collapsedGroups, node.Location, destination, creatingGroup);
            await PersistGroupsAsync(change, creatingGroup);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            if (editingGroup == node)
                GroupFeedback = error.Message;
            throw;
        }
    }));

    /// <summary>仅修改最后一层名称，避免重命名误移动整棵子树。</summary>
    /// <param name="node">正在编辑的节点。</param>
    /// <returns>新项目名或原父路径下的分组路径。</returns>
    static string RenameDestination(ServerGroupNode node)
    {
        string name = node.RenameInput.Trim();
        if (name.Length == 0 || name.Contains('/') || name.Contains('\\') || node.RenameInput.Any(char.IsControl))
            throw new InvalidDataException(Translate("请输入名称，不能包含路径分隔符或控制字符。", "Enter a name without path separators or control characters."));
        return node.Parent is { CanEdit: true } parent ? parent.Location.Path + "/" + name : name;
    }

    /// <summary>原位改名，影响数量包含搜索时隐藏的设备。</summary>
    /// <param name="node">项目、普通分组或虚拟未分组。</param>
    internal void BeginGroupRename(ServerGroupNode node)
    {
        if (!IsActiveGroupNode(node) || node.IsRenaming)
            return;
        EndGroupEdit();
        editingGroup = node;
        creatingGroup = false;
        int count = items.Count(server => InMaintenanceGroup(server, node.Location));
        GroupFeedback = Translate($"涉及 {count} 台服务器（含隐藏项） · Enter 保存，Esc 取消",
            $"{count} servers incl. hidden · Enter to save, Esc to cancel");
        node.RenameInput = node.Title;
        node.IsRenaming = true;
        OnPropertyChanged(nameof(EditingName));
    }

    /// <summary>复制有效项目名，不改变当前服务器或项目范围。</summary>
    /// <param name="node">发起操作的项目。</param>
    /// <returns>剪贴板写入完成的任务。</returns>
    internal Task CopyProjectAsync(ServerGroupNode node) => RunGuardedAsync(() =>
        IsActiveGroupNode(node) && node.Parent == null ? dialogs.CopyAsync(node.Location.Project) : Task.CompletedTask);

    /// <summary>在原页脚位置进入路径编辑状态，不增加新的窗口或工具栏。</summary>
    /// <param name="node">已有组或新组的父节点。</param>
    /// <param name="create">新增时预填父路径，否则显示当前完整路径。</param>
    internal void BeginGroupEdit(ServerGroupNode node, bool create)
    {
        if (!IsActiveGroupNode(node) || !(create ? node.CanCreate : node.CanEdit))
            return;
        EndGroupEdit();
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
        var previous = editingGroup;
        editingGroup = null;
        previous.IsRenaming = false;
        GroupFeedback = "";
        OnPropertyChanged(nameof(EditingName));
        OnPropertyChanged(nameof(GroupEditing));
    }

    /// <summary>确认设备数量和最终归属后移除分类，保留全部服务器及其部署包。</summary>
    /// <param name="node">待移除的项目或分组。</param>
    /// <returns>取消或保存完成任务。</returns>
    internal Task RemoveGroupAsync(ServerGroupNode node) => RunGuardedAsync(async () =>
    {
        if (!IsActiveGroupNode(node) || node.Location.Path == "/" || !Writable())
            return;
        var change = ServerTreeChange.Plan(items, groupDirectory, collapsedGroups, node.Location, null, false);
        int count = change.Changes.Count;
        string message;
        if (node.Parent == null)
        {
            string next = change.Changes.Values.First().Project;
            message = Translate($"删除项目「{node.Title}」？全部 {count} 台服务器及子分组将移到「{next}」，保留部署包关联。",
                $"Delete project “{node.Title}”? All {count} servers and their groups will move to “{next}” with package assignments intact.");
        }
        else
        {
            message = node.Location.Project + " / " + node.Location.Path +
                Translate($"\n删除分组及子组，保留全部 {count} 台服务器并移到上级。", $"\nDelete this group and its children. Keep all {count} servers in the parent.");
        }
        string title = node.Parent == null ? Translate("删除项目", "Delete project") : Translate("删除分组", "Delete group");
        if (await dialogs.ConfirmAsync(title, message) && IsActiveGroupNode(node))
            await PersistGroupsAsync(change);
    });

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
        var changes = new Dictionary<Target, ServerGroupPath>(ReferenceEqualityComparer.Instance)
        {
            [row.Server] = node.Location with { Path = node.CanEdit ? node.Location.Path : "" }
        };
        string path = node.CanEdit ? node.Location.Path : "/";
        var collapsed = collapsedGroups.Where(key => key.Project != row.Server.Project ||
            key.Path != "" && !ServerGroups.Contains(path, key.Path));
        await PersistGroupsAsync(new(changes, ServerGroups.ValidateDirectory(directory), [.. collapsed]));
    });

    /// <summary>保存完整快照，成功后仅更新原实例的归属，保留 SSH 会话、当前服务和服务器选择。</summary>
    /// <param name="change">设备、空组和折叠状态的变更计划。</param>
    /// <param name="revealEmptyGroup">新建空组后清除旧查询，让新组立即显示。</param>
    /// <returns>保存并刷新后的任务。</returns>
    async Task PersistGroupsAsync(ServerTreeChange change, bool revealEmptyGroup = false)
    {
        if (closing || batch != null || change.Changes.Keys.Any(IsBusy))
            throw new InvalidOperationException(Translate("服务器忙，请等待任务完成。", "Servers are busy. Wait for these tasks to finish."));
        string previousQuery = Query;
        var snapshot = items.Select(server => change.Changes.TryGetValue(server, out var path) ?
            server with { Project = path.Project, GroupPath = path.Path } : server).ToList();
        await SaveAsync(snapshot, packages, directory: change.Directory);
        bool renamedProject = false;
        foreach (var (server, path) in change.Changes)
        {
            if (server.Project != path.Project)
            {
                renamedProject = true;
                if (project == server.Project)
                    project = path.Project;
                server.Project = path.Project;
            }
            server.GroupPath = path.Path;
        }
        groupDirectory = change.Directory;
        collapsedGroups.Clear();
        collapsedGroups.UnionWith(change.Collapsed);
        if (renamedProject)
        {
            replacingProjects = true;
            try
            {
                Projects = ProjectScope.Create(items);
                OnPropertyChanged(nameof(Projects));
                OnPropertyChanged(nameof(Project));
            }
            finally { replacingProjects = false; }
        }
        // 不覆盖保存期间用户新输入的查询。仅当原搜索会隐藏新组或当前设备时解除过滤。
        if (Query.Length > 0 && Query == previousQuery && (revealEmptyGroup ||
            Current != null && change.Changes.ContainsKey(Current) && !ServerGroups.Matches(Current, Query)))
            Query = "";
        else
            RefreshRows();
        QueueServerView();
        if (renamedProject)
            QueuePreferences();
    }
}
