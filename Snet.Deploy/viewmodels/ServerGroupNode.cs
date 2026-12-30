using MaterialDesignThemes.Wpf;

namespace Snet.Deploy;

/// <summary>服务器树中的项目或分组标题，在线计数只更新受影响的祖先节点。</summary>
internal sealed class ServerGroupNode : BindNotify
{
    int online;
    int total;

    /// <summary>创建分组，项目根、未分组与项目内路径使用不同标识。</summary>
    /// <param name="location">项目与路径，斜杠单独表示未分组。</param>
    /// <param name="parent">上级标题，项目自身无上级。</param>
    /// <param name="expanded">是否显示子节点。</param>
    /// <param name="owner">处理分组和列表操作的工作台。</param>
    public ServerGroupNode(ServerGroupPath location, ServerGroupNode? parent, bool expanded, MainWindowModel owner)
    {
        Location = location;
        Parent = parent;
        Expanded = expanded;
        Level = parent == null ? 0 : parent.Level + 1;
        ToggleCommand = new RelayCommand(() => owner.ToggleGroup(this));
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

    /// <summary>仅手工命名组允许改名和删除。</summary>
    public bool CanEdit => Parent != null && Location.Path != "/";

    /// <summary>在线占当前筛选结果的台数。</summary>
    public string CountText => Translate($"在线 {online} / {total}", $"{online} / {total} online");

    /// <summary>展开或折叠当前层级。</summary>
    public IRelayCommand ToggleCommand { get; }

    /// <summary>创建子组。</summary>
    public IRelayCommand CreateCommand { get; }

    /// <summary>编辑项目内完整路径，允许同时修改上级分组。</summary>
    public IRelayCommand EditCommand { get; }

    /// <summary>删除分组并保留所有服务器。</summary>
    public IAsyncRelayCommand DeleteCommand { get; }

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
