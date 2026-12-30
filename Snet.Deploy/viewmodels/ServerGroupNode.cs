using MaterialDesignThemes.Wpf;

namespace Snet.Deploy;

/// <summary>服务器树中的项目或分组标题，在线计数只更新受影响的祖先节点。</summary>
internal sealed class ServerGroupNode : BindNotify
{
    int online;
    int total;
    readonly MainWindowModel owner;

    /// <summary>创建分组，项目根、未分组与项目内路径使用不同标识。</summary>
    /// <param name="location">项目与路径，斜杠单独表示未分组。</param>
    /// <param name="parent">上级标题，项目自身无上级。</param>
    /// <param name="expanded">是否显示子节点。</param>
    /// <param name="owner">处理分组和列表操作的工作台。</param>
    public ServerGroupNode(ServerGroupPath location, ServerGroupNode? parent, bool expanded, MainWindowModel owner)
    {
        this.owner = owner;
        Location = location;
        Parent = parent;
        Expanded = expanded;
        Level = parent == null ? 0 : parent.Level + 1;
        ToggleCommand = new RelayCommand(() => owner.ToggleGroup(this));
        MenuCommand = new RelayCommand(OpenMenu);
        RenameCommand = new RelayCommand(() => owner.BeginGroupRename(this));
        CreateCommand = new RelayCommand(() => owner.BeginGroupEdit(this, true));
        EditCommand = new RelayCommand(() => owner.BeginGroupEdit(this, false));
        DeleteCommand = new AsyncRelayCommand(() => owner.RemoveGroupAsync(this));
    }

    /// <summary>分组标题和服务器行共用虚拟化列表。</summary>
    public bool IsGroup => true;

    /// <summary>到组的层级标识。</summary>
    public ServerGroupPath Location { get; }

    /// <summary>项目层级为零。</summary>
    internal int Level { get; }

    /// <summary>上一级标题。</summary>
    internal ServerGroupNode? Parent { get; }

    /// <summary>直属服务器，保持用户配置顺序。</summary>
    internal List<ServerRowViewModel> Members { get; } = [];

    /// <summary>按名称排列的下级分组。</summary>
    internal List<ServerGroupNode> Children { get; } = [];

    /// <summary>可见的层级缩进，限制极深分组占用的空间。</summary>
    public Thickness Indent => new(Math.Min(Level * 12, 60), 0, 0, 0);

    /// <summary>组名与服务器数的标题提示。</summary>
    public string Title => Location.Path switch
    {
        "" => Location.Project,
        "/" => Translate("未分组", "Ungrouped"),
        _ => Location.Path[(Location.Path.LastIndexOf('/') + 1)..]
    };

    /// <summary>鼠标悬停显示完整路径和拖动提示。</summary>
    public string Tip => Location.Project + (Parent == null ? "" : " / " + (CanEdit ? Location.Path : Title)) +
        Translate("\n拖入同项目服务器以移动分组。", "\nDrop a server from this project to move it here.");

    /// <summary>节点图标。</summary>
    public PackIconKind Icon => Parent == null ? PackIconKind.FolderMultipleOutline :
        Expanded ? PackIconKind.FolderOpenOutline : PackIconKind.FolderOutline;

    /// <summary>展开方向。</summary>
    public PackIconKind Chevron => Expanded ? PackIconKind.ChevronDown : PackIconKind.ChevronRight;

    /// <summary>当前分组是否展开。</summary>
    public bool Expanded { get; private set; }

    /// <summary>项目和普通组可以创建子组。</summary>
    public bool CanCreate => Location.Path != "/" && Level < 8;

    /// <summary>只有有实际路径的分组可以移动或作为设备的目标路径。</summary>
    public bool CanEdit => Parent != null && Location.Path != "/";

    /// <summary>当前行可执行的操作，在打开菜单时才构建。</summary>
    public IReadOnlyList<MenuAction> Actions { get; private set; } = [];

    /// <summary>右键和悬停按钮共用同一个浮层。</summary>
    public bool MenuOpen
    {
        get => GetProperty(() => MenuOpen);
        set => SetProperty(() => MenuOpen, value);
    }

    /// <summary>是否用名称输入框临时替换本行标题。</summary>
    public bool IsRenaming
    {
        get => GetProperty(() => IsRenaming);
        internal set => SetProperty(() => IsRenaming, value);
    }

    /// <summary>未提交的单层名称，输入时不更改项目、分组或设备标识。</summary>
    public string RenameInput
    {
        get => GetProperty(() => RenameInput) ?? "";
        set => SetProperty(() => RenameInput, value ?? "");
    }

    /// <summary>区分已有项目、命名分组及未分组设备的命名操作。</summary>
    public string RenameTitle => Parent == null ? Translate("重命名项目", "Rename project") :
        CanEdit ? Translate("重命名分组", "Rename group") : Translate("命名分组", "Name group");

    /// <summary>打开当前节点的菜单。</summary>
    public IRelayCommand MenuCommand { get; }

    /// <summary>进入就地名称编辑。</summary>
    public IRelayCommand RenameCommand { get; }

    /// <summary>提交工作台中唯一正在编辑的名称。</summary>
    public IAsyncRelayCommand ApplyCommand => owner.ApplyGroupCommand;

    /// <summary>取消编辑，恢复原有名称。</summary>
    public IRelayCommand CancelCommand => owner.CancelGroupCommand;

    /// <summary>在线占当前筛选结果的台数。</summary>
    public string CountText => Translate($"在线 {online} / {total}", $"{online} / {total} online");

    /// <summary>展开或折叠当前层级。</summary>
    public IRelayCommand ToggleCommand { get; }

    /// <summary>创建子组。</summary>
    public IRelayCommand CreateCommand { get; }

    /// <summary>编辑项目内完整路径，允许同时修改上级分组。</summary>
    public IRelayCommand EditCommand { get; }

    /// <summary>删除项目或分组并保留所有服务器。</summary>
    public IAsyncRelayCommand DeleteCommand { get; }

    /// <summary>按节点能力构建菜单。未分组为虚拟节点，不提供移动、删除和新增子组。</summary>
    void OpenMenu()
    {
        // 同一次展开只构建一次，重复右键或菜单键不能替换正在接收输入的按钮。
        if (MenuOpen || IsRenaming || !owner.IsActiveGroupNode(this))
            return;
        var actions = new List<MenuAction>(6);
        if (CanCreate)
            actions.Add(Action(nameof(PackIconKind.FolderPlusOutline), Parent == null ? Translate("新建分组", "New group") :
                Translate("新建子分组", "New subgroup"), () => CreateCommand.Execute(null)));
        if (Location.Path == "/")
            actions.Add(Action(nameof(PackIconKind.PencilOutline), RenameTitle, () => RenameCommand.Execute(null)));
        actions.Add(AsyncAction(nameof(PackIconKind.ServerPlus), Translate("添加服务器", "Add server"), () => owner.AddGroupServerAsync(this)));
        if (Location.Path != "/")
            actions.Add(Action(nameof(PackIconKind.PencilOutline), RenameTitle, () => RenameCommand.Execute(null)));
        if (Parent == null)
            actions.Add(AsyncAction(nameof(PackIconKind.ContentCopy), Translate("复制项目名称", "Copy project name"), () => owner.CopyProjectAsync(this)));
        if (CanEdit)
            actions.Add(Action(nameof(PackIconKind.FolderMoveOutline), Translate("移动分组", "Move group"), () => EditCommand.Execute(null)));
        actions.Add(AsyncAction(nameof(PackIconKind.LightningBoltOutline), Translate("批量运维", "Batch maintenance"), () => owner.OpenGroupMaintenanceAsync(this)));
        if (Location.Path != "/")
            actions.Add(AsyncAction(nameof(PackIconKind.DeleteOutline), Parent == null ? Translate("删除项目", "Delete project") :
                Translate("删除分组", "Delete group"), () => DeleteCommand.ExecuteAsync(null)));
        Actions = actions;
        OnPropertyChanged(nameof(Actions));
        MenuOpen = true;
    }

    /// <summary>将本地编辑命令包装成与服务器菜单相同的菜单项。</summary>
    /// <param name="icon">主题图标。</param>
    /// <param name="title">本地化标题。</param>
    /// <param name="execute">进入编辑模式的同步命令。</param>
    /// <returns>菜单项。</returns>
    MenuAction Action(string icon, string title, Action execute) => AsyncAction(icon, title, () =>
    {
        execute();
        return Task.CompletedTask;
    });

    /// <summary>执行前先关闭浮层并复核节点身份，拒绝过期菜单。</summary>
    /// <param name="icon">主题图标。</param>
    /// <param name="title">本地化标题。</param>
    /// <param name="execute">工作台操作。</param>
    /// <returns>绑定到当前节点的菜单项。</returns>
    MenuAction AsyncAction(string icon, string title, Func<Task> execute) => new(icon, title, new AsyncRelayCommand(async () =>
    {
        MenuOpen = false;
        if (owner.IsActiveGroupNode(this))
            await execute();
    }));

    /// <summary>在构造树阶段把服务器计入所有祖先。</summary>
    /// <param name="row">新加入的服务器。</param>
    internal void Add(ServerRowViewModel row)
    {
        Members.Add(row);
        row.Parent = this;
        row.Online = row.Server.SshVerified;
        for (var node = this; node != null; node = node.Parent)
        {
            node.total++;
            if (row.Online)
                node.online++;
        }
    }

    /// <summary>主机联机状态变化时，仅修正当前路径上的计数。</summary>
    /// <param name="change">连接成功加一，失联减一。</param>
    internal void AdjustOnline(int change)
    {
        for (var node = this; node != null; node = node.Parent)
        {
            node.online += change;
            node.OnPropertyChanged(nameof(CountText));
        }
    }

    /// <summary>只更新本组展开状态和图标，避免重建全部服务器命令对象。</summary>
    internal void Toggle()
    {
        Expanded = !Expanded;
        OnPropertyChanged(nameof(Chevron));
        OnPropertyChanged(nameof(Icon));
    }

    /// <summary>把展开节点平铺到同一个虚拟化列表，折叠时不创建任何子项视图。</summary>
    /// <param name="entries">按前序排列的节点和服务器。</param>
    internal void AppendTo(List<object> entries)
    {
        entries.Add(this);
        if (!Expanded)
            return;
        foreach (var child in Children)
            child.AppendTo(entries);
        entries.AddRange(Members);
    }
}
