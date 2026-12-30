namespace Snet.Deploy;

/// <summary>工作台菜单和工具栏的命令绑定。</summary>
internal sealed partial class MainWindowModel
{
    /// <summary>添加服务器。</summary>
    public IRelayCommand AddCommand => addCommand ??= new RelayCommand(() => EditServer(null));
    private IRelayCommand? addCommand;

    /// <summary>启动当前项目的批次。</summary>
    public IAsyncRelayCommand DeployAllCommand => deployAllCommand ??= new AsyncRelayCommand(() => BatchAsync(false));
    private IAsyncRelayCommand? deployAllCommand;

    /// <summary>重新部署失败项目。</summary>
    public IAsyncRelayCommand RetryCommand => retryCommand ??= new AsyncRelayCommand(() => BatchAsync(true));
    private IAsyncRelayCommand? retryCommand;

    /// <summary>停止所有批次及任务。</summary>
    public IRelayCommand CancelAllCommand => cancelAllCommand ??= new RelayCommand(() => StopAll());
    private IRelayCommand? cancelAllCommand;

    /// <summary>仅结束实时查看。</summary>
    public IRelayCommand StopWatchingCommand => stopWatchingCommand ??= new RelayCommand(() => StopWatching());
    private IRelayCommand? stopWatchingCommand;

    /// <summary>编辑当前目标。</summary>
    public IRelayCommand EditCommand => editCommand ??= new RelayCommand(() => { if (Current != null) EditServer(Current); });
    private IRelayCommand? editCommand;

    /// <summary>请求恢复上一版。</summary>
    public IAsyncRelayCommand RollbackCommand => rollbackCommand ??= new AsyncRelayCommand(() => Current == null ? Task.CompletedTask : RollbackAsync(Current));
    private IAsyncRelayCommand? rollbackCommand;

    /// <summary>导入配置并自检。</summary>
    public IAsyncRelayCommand ImportCommand => importCommand ??= new AsyncRelayCommand(() => ImportAsync());
    private IAsyncRelayCommand? importCommand;

    /// <summary>切换导出菜单，根据用户选择备份本机设置或分享清单。</summary>
    public IAsyncRelayCommand<string> ExportCommand => exportCommand ??= new AsyncRelayCommand<string>(ExportAsync);
    private IAsyncRelayCommand<string>? exportCommand;

    /// <summary>清空界面日志。</summary>
    public IAsyncRelayCommand ClearCommand => clearCommand ??= new AsyncRelayCommand(ClearLogAsync);
    private IAsyncRelayCommand? clearCommand;

    /// <summary>复制全部日志。</summary>
    public IAsyncRelayCommand CopyCommand => copyCommand ??= new AsyncRelayCommand(() => RunGuardedAsync(() => dialogs.CopyAsync(Output)));
    private IAsyncRelayCommand? copyCommand;

    /// <summary>复制当前页完整的预检或版本信息，包含可换行的错误详情和目录。</summary>
    public IAsyncRelayCommand CopyResultsCommand => copyResultsCommand ??= new AsyncRelayCommand(() =>
        RunGuardedAsync(() => dialogs.CopyAsync(VersionsVisible ? VersionText : StatusReport)));
    private IAsyncRelayCommand? copyResultsCommand;

    /// <summary>切换下一页。</summary>
    public IRelayCommand NextCommand => nextCommand ??= new RelayCommand(() => ChangePage(1));
    private IRelayCommand? nextCommand;

    /// <summary>返回上一页。</summary>
    public IRelayCommand PreviousCommand => previousCommand ??= new RelayCommand(() => ChangePage(-1));
    private IRelayCommand? previousCommand;

    /// <summary>打开所有项目共用的批量发布设置，不依赖当前是否已选择服务器。</summary>
    public IRelayCommand RolloutCommand => rolloutCommand ??= new RelayCommand(EditRollout);
    private IRelayCommand? rolloutCommand;

    /// <summary>按页签编号切换详情。</summary>
    public IRelayCommand<string> TabCommand => tabCommand ??= new RelayCommand<string>(value =>
    {
        int index = int.Parse(value!);
        if (preferredTab != index)
        {
            preferredTab = index;
            QueuePreferences();
        }
        if (index != Tab || index is not (3 or 5 or 6) || Files == null && Network == null && Terminal == null && networkSource == null)
            ShowTab(index);
    });
    private IRelayCommand<string>? tabCommand;

    /// <summary>创建工作台会话，演示模式完全跳过真实服务器存储。</summary>
    /// <param name="dialogs">工作台对话框及剪贴板服务。</param>
    /// <param name="options">启动方式和演示选项。</param>
    public MainWindowModel(IDesktopDialogs dialogs, StartupOptions options)
    {
        this.dialogs = dialogs;
        uiMessage.OnInfoEventAsync += ReceiveLogAsync;
        _ = uiMessage.StartAsync(intervalMs: 120, maxLength: ActivityLog.MaximumLength);
        preview = options.Preview;
        ParallelLimit = 2;
        StopAfterFailure = true;
        BackupRetentionCount = 3;
        if (preview && !options.Arguments.Contains("--empty"))
        {
            Demo();
            packages.Add(PackageProfile.From(items[0] with { ReleaseVersion = "1.4.2" }, "Monitor"));
            packages.Add(PackageProfile.From(items[0] with { Entry = "Gateway.dll", Source = @"D:\Publish\Gateway.zip", Folder = "/opt/snet/gateway", Service = "snet-gateway", ListenUrl = "http://0.0.0.0:7010", ReleaseVersion = "2.1.0" }, "Gateway"));
            packages.Add(PackageProfile.From(items[0] with { Entry = "Worker.dll", Service = "snet-worker", Folder = "/opt/snet/worker", ListenUrl = "", ReleaseVersion = "1.2.4" }, "Worker"));
            for (int i = 0; i < items.Count; i++)
            {
                items[i].PackageIds = i == 0 ? [packages[0].Id, packages[1].Id] : [packages[i % 3].Id];
                items[i] = packages[i % 3].Bind(items[i]);
            }
        }
        Current = items.FirstOrDefault();
        Tab = 1;
        Refresh();
        if (preview)
            Log(Translate("离线演示 · 不连接服务器", "Offline demonstration"));
        else
            WorkspaceReady = LoadWorkspaceAsync();
    }

    bool loading;

    /// <summary>后台读取配置并解密凭据，完成前不允许用空工作区覆盖原配置。</summary>
    /// <returns>本地配置加载与工作台初始化任务。</returns>
    async Task LoadWorkspaceAsync()
    {
        loading = true;
        readOnly = true;
        try
        {
            var workspace = await Task.Run(Config.LoadWorkspace, lifetime.Token);
            await LoadGroupsAsync(workspace);
            var selected = await LoadPreferencesAsync(workspace);
            if (closing)
                return;
            items.AddRange(workspace.Servers);
            packages = workspace.Packages;
            readOnly = false;
            Current = selected;
            Refresh();
            Log(Translate("就绪。首次连接请核对 SSH 主机指纹。", "Ready. Verify the SSH fingerprint on first connection."));
        }
        catch (Exception error)
        {
            readOnly = true;
            Log(error.Message, "Error");
        }
        finally
        {
            loading = false;
            OnPropertyChanged(nameof(Welcome));
        }
    }
}
