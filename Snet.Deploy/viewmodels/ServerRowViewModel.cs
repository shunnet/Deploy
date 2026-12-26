namespace Snet.Deploy;

/// <summary>服务器列表行，操作菜单仅在打开时构建。</summary>
internal sealed class ServerRowViewModel : BindNotify
{
    private readonly MainWindowModel owner;

    /// <summary>将命令固定到本行目标，不依赖全局选中状态。</summary>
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

    /// <summary>发布到当前服务器。</summary>
    public IAsyncRelayCommand DeployCommand => deployCommand ??= new AsyncRelayCommand(() => owner.DeployOneAsync(Server));
    private IAsyncRelayCommand? deployCommand;

    /// <summary>取消当前服务器的任务。</summary>
    public IRelayCommand CancelCommand => cancelCommand ??= new RelayCommand(() => owner.Stop(Server));
    private IRelayCommand? cancelCommand;

    /// <summary>核对指纹并测试连接。</summary>
    public IAsyncRelayCommand TestCommand => testCommand ??= new AsyncRelayCommand(() => owner.TestAsync(Server));
    private IAsyncRelayCommand? testCommand;

    /// <summary>显示针对当前目标的操作。</summary>
    public IRelayCommand MenuCommand => menuCommand ??= new RelayCommand(OpenMenu);
    private IRelayCommand? menuCommand;

    /// <summary>按当前状态构建的可用服务操作。</summary>
    public System.Collections.ObjectModel.ObservableCollection<MenuAction> Actions { get; } = [];


    /// <summary>与浮层的关闭状态双向同步。</summary>
    public bool MenuOpen
    {
        get => GetProperty(() => MenuOpen);
        set => SetProperty(() => MenuOpen, value);
    }

    /// <summary>本地化状态。</summary>
    public string Status => Display(Server.State);

    /// <summary>连接地址。</summary>
    public string Connection => $"{Server.User}@{Server.Host}:{Server.Port}";

    /// <summary>显示异常提示色。</summary>
    public bool Failure => Server.State.Contains("失败") || Server.State == "离线";

    /// <summary>显示成功状态。</summary>
    public bool Success => Server.State is "已连接" or "已部署" or "预检通过" or "已完成";

    /// <summary>刷新服务状态及指示颜色。</summary>
    public void Update() => OnPropertyChanged(string.Empty);

    /// <summary>操作前关闭菜单，防止嵌套弹窗抢占焦点。</summary>
    void OpenMenu()
    {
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
