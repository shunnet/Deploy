using MaterialDesignThemes.Wpf;

namespace Snet.Deploy;

/// <summary>服务器列表行，操作菜单仅在打开时构建。</summary>
internal sealed class ServerRowViewModel : BindNotify
{
    private readonly MainWindowModel owner;

    /// <summary>将命令固定到本行目标，不依赖全局选中状态。</summary>
    /// <param name="server">当前行的服务目标。</param>
    /// <param name="owner">处理操作命令的工作台。</param>
    public ServerRowViewModel(Target server, MainWindowModel owner)
    {
        this.owner = owner;
        Server = server;
    }

    /// <summary>本行表示的目标。</summary>
    public Target Server
    {
        get;
    }

    /// <summary>用于复用列表容器模板，服务器行与分组标题分开绘制。</summary>
    public bool IsGroup => false;

    /// <summary>所属的分组或未分组节点。普通列表不存在父组。</summary>
    internal ServerGroupNode? Parent { get; set; }

    /// <summary>上次计入祖先统计的 SSH 状态，忽略与连接无关的行更新。</summary>
    internal bool Online { get; set; }

    /// <summary>仅在树视图为名称提供层级缩进，操作按钮与状态列保持位置。</summary>
    public Thickness Indent => new(Parent == null ? 0 : Math.Min((Parent.Level + 1) * 12, 72), 0, 4, 0);

    /// <summary>名称提示中显示分组、手工标签和本次连接采集的硬件。</summary>
    public string NameTip
    {
        get
        {
            string details = string.Join("  ·  ", ServerGroups.Labels(Server).Distinct(StringComparer.OrdinalIgnoreCase));
            return Server.Name + "\n" + Server.Project + (Server.GroupPath == "" ? "" : " / " + Server.GroupPath)
                + (details == "" ? "" : "\n" + details);
        }
    }

    /// <summary>发布到当前服务器。</summary>
    public IAsyncRelayCommand DeployCommand => deployCommand ??= new AsyncRelayCommand(() =>
        owner.SelectActionRow(this) ? owner.DeployOneAsync(Server) : Task.CompletedTask);
    private IAsyncRelayCommand? deployCommand;

    /// <summary>取消当前服务器的任务。</summary>
    public IRelayCommand CancelCommand => cancelCommand ??= new RelayCommand(() =>
    {
        if (owner.SelectActionRow(this))
            owner.Stop(Server);
    });
    private IRelayCommand? cancelCommand;

    /// <summary>核对指纹并测试连接。</summary>
    public IAsyncRelayCommand TestCommand => testCommand ??= new AsyncRelayCommand(() =>
        owner.SelectActionRow(this, testConnection: true) ? owner.TestAsync(Server) : Task.CompletedTask);
    private IAsyncRelayCommand? testCommand;

    /// <summary>显示针对当前目标的操作。</summary>
    public IRelayCommand MenuCommand => menuCommand ??= new RelayCommand(OpenMenu);
    private IRelayCommand? menuCommand;

    /// <summary>按当前状态构建的可用服务操作。</summary>
    public System.Collections.ObjectModel.ObservableCollection<MenuAction> Actions { get; } = [];

    /// <summary>本次打开时是否提供远程操作。连接恢复后下次展开才补入新命令，避免移动当前点击目标。</summary>
    private bool menuIncludesRemoteActions;

    /// <summary>与浮层的关闭状态双向同步。</summary>
    public bool MenuOpen
    {
        get => GetProperty(() => MenuOpen);
        set => SetProperty(() => MenuOpen, value);
    }

    /// <summary>允许发布抢占自动预检和实时查看，排队中不重复派发。</summary>
    public bool CanDeploy => owner.CanDeploy(Server);

    /// <summary>当前行是否可以执行取消任务。</summary>
    public bool Busy => owner.IsBusy(Server);

    /// <summary>连接测试只允许在可用的服务器上发起。</summary>
    public bool CanTest => !Busy && !owner.Saving;

    /// <summary>预检、部署预约或保存期间禁止发起文件对比及恢复检查。</summary>
    public bool CanCheckRelease => Server.SshVerified && CanTest;

    /// <summary>诊断过程结束后仍要显示尚未解决的部署失败。</summary>
    bool DeploymentFailed => !Busy && Server.State != TargetState.Offline && Server.LastDeployment == DeploymentOutcome.Failed;

    /// <summary>本地化状态。</summary>
    public string Status => (DeploymentFailed ? TargetState.DeploymentFailed : Server.State).Text(Server.UserService);

    /// <summary>使用原始操作状态选择图标，保留历史部署失败的优先级。</summary>
    public PackIconKind StatusIcon => Server.State switch
    {
        _ when Failure => PackIconKind.AlertCircleOutline,
        _ when Success => PackIconKind.CheckCircleOutline,
        TargetState.Deploying => PackIconKind.CloudUploadOutline,
        TargetState.Connecting => PackIconKind.LanConnect,
        TargetState.ConfiguringNetwork => PackIconKind.IpNetworkOutline,
        TargetState.Checking => PackIconKind.ClipboardCheckOutline,
        TargetState.Comparing => PackIconKind.FileCompare,
        TargetState.InspectingRelease => PackIconKind.BackupRestore,
        TargetState.Restoring => PackIconKind.Undo,
        _ when Busy => PackIconKind.ProgressClock,
        _ => PackIconKind.ClockOutline
    };

    /// <summary>显示最新诊断状态及保留的部署错误。</summary>
    public string StatusDetail => string.Join("\n", new[] { Server.State.Text(Server.UserService), Server.LastDeploymentError }.Where(text => text.Length > 0));

    /// <summary>显示本行正在管理的服务器、服务及 systemd 范围。</summary>
    public string ServiceContext => $"{Server.Name}  ·  {Connection}\n{Server.Unit}  ·  " +
        (Server.UserService ? App.Translate("用户级") : App.Translate("系统级"));

    /// <summary>连接地址。</summary>
    public string Connection => $"{Server.User}@{Server.Host}:{Server.Port}";

    /// <summary>显示异常提示色。</summary>
    public bool Failure => DeploymentFailed || Server.State is TargetState.DeploymentFailed or TargetState.Failed or TargetState.Offline;

    /// <summary>显示成功状态。</summary>
    public bool Success => !Failure && Server.State is TargetState.Connected or TargetState.Deployed or TargetState.Ready or TargetState.Completed;

    /// <summary>刷新服务状态及指示颜色。</summary>
    public void Update()
    {
        if (Parent != null && Online != Server.SshVerified)
        {
            Online = Server.SshVerified;
            Parent.AdjustOnline(Online ? 1 : -1);
        }
        // 其他主机发布结束或保存配置会刷新整表，仅在本菜单中的远程操作失效时收起。
        if (MenuOpen && menuIncludesRemoteActions && Server.State == TargetState.Offline)
            MenuOpen = false;
        OnPropertyChanged(string.Empty);
    }

    /// <summary>只在首次展开时生成命令，执行前收起菜单以免与后续对话框争夺焦点。</summary>
    void OpenMenu()
    {
        if (MenuOpen || !owner.SelectActionRow(this))
            return;
        menuIncludesRemoteActions = Server.State != TargetState.Offline;
        Actions.Clear();
        owner.AddOperations(Server, (glyph, title, action) => Actions.Add(new MenuAction(glyph, title, new AsyncRelayCommand(async () =>
        {
            MenuOpen = false;
            await action();
        }))));
        OnPropertyChanged(nameof(Actions));
        MenuOpen = true;
    }
}
