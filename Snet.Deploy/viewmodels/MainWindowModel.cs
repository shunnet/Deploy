using Snet.Windows.Controls.handler;
using Snet.Model.data;

namespace Snet.Deploy;

/// <summary>维护工作台的查询、分页、目标选择、日志及可取消的会话状态。</summary>
internal sealed partial class MainWindowModel : BindNotify, IDisposable
{
    readonly IDesktopDialogs dialogs;
    readonly List<Target> items = [];
    readonly UiCancellation lifetime = new();
    readonly Dictionary<Target, UiCancellation> active = new(ReferenceEqualityComparer.Instance);
    readonly UiMessageHandler uiMessage = UiMessageHandler.Instance("Snet.Deploy.Console");
    readonly bool preview;
    bool readOnly;
    bool closing;
    int page;
    string project = "";
    IReadOnlyList<ServerRowViewModel> rows = [];
    int resultCount;

    /// <summary>普通列表最多二十行，树形模式按虚拟化视图生成节点。</summary>
    public IReadOnlyList<ServerRowViewModel> Rows => rows;

    /// <summary>当前页选中项，通过引用匹配，避免记录值发生变化时失选。</summary>
    public ServerRowViewModel? SelectedRow
    {
        get => rows.FirstOrDefault(row => ReferenceEquals(row.Server, Current));
        set
        {
            if (value != null && !ReferenceEquals(value.Server, Current))
                Select(value.Server);
        }
    }

    /// <summary>项目范围按配置变化重建，筛选键与翻译分离。</summary>
    public ProjectScope[] Projects { get; private set; } = ProjectScope.Create([]);

    /// <summary>批量操作的项目范围，搜索仅影响定位。</summary>
    public ProjectScope Project
    {
        get => Projects.First(scope => scope.Key == project);
        set
        {
            // 初次替换下拉选项时忽略控件回传的默认首行，保留读取到的项目范围。
            if (loading || replacingProjects || value == null || value.Key == project || !Projects.Contains(value))
                return;
            project = value.Key;
            page = 0;
            RefreshRows();
            QueuePreferences();
            OnPropertyChanged(nameof(Project));
        }
    }

    /// <summary>搜索名称或地址时重置页码，保留批处理范围。</summary>
    public string Query
    {
        get => GetProperty(() => Query) ?? "";
        set
        {
            if (SetProperty(() => Query, value ?? ""))
            {
                page = 0;
                RefreshRows();
            }
        }
    }

    /// <summary>有界的日志文本。</summary>
    public string Output
    {
        get => GetProperty(() => Output) ?? "";
        private set => SetProperty(() => Output, value[^Math.Min(value.Length, ActivityLog.MaximumLength)..]);
    }

    /// <summary>每批同时部署的服务器数。</summary>
    public int ParallelLimit
    {
        get => GetProperty(() => ParallelLimit);
        private set => SetProperty(() => ParallelLimit, value);
    }

    /// <summary>任一任务失败后是否取消后续批次。</summary>
    public bool StopAfterFailure
    {
        get => GetProperty(() => StopAfterFailure);
        private set => SetProperty(() => StopAfterFailure, value);
    }

    /// <summary>是否在部署成功后清理该服务的过期备份，默认关闭。</summary>
    public bool AutoCleanBackups
    {
        get => GetProperty(() => AutoCleanBackups);
        private set => SetProperty(() => AutoCleanBackups, value);
    }

    /// <summary>每个服务目录保留的最新备份份数，关闭清理时仍保留上次选择。</summary>
    public int BackupRetentionCount
    {
        get => GetProperty(() => BackupRetentionCount);
        private set => SetProperty(() => BackupRetentionCount, value);
    }

    /// <summary>供本次部署捕获的保留上限，零表示禁用自动清理。</summary>
    internal int BackupRetentionLimit => AutoCleanBackups ? BackupRetentionCount : 0;

    /// <summary>当前目标的完整 SSH 地址。</summary>
    public string Endpoint => Current == null ? "" : $"{Current.User}@{Current.Host}:{Current.Port}";

    Target? current;

    /// <summary>当前选中的服务器，按实例标识变更，避免等值记录保留旧引用。</summary>
    public Target? Current
    {
        get => current;
        private set
        {
            if (ReferenceEquals(current, value))
                return;
            current = value;
            QueuePreferences();
            OnPropertyChanged(nameof(Current));
        }
    }

    /// <summary>工作区标题。</summary>
    public string CurrentName => Current?.Name ?? App.Translate("请选择服务器");

    /// <summary>服务启动命令预览。</summary>
    public string StartCommand => Current is { } target ? (target with { DotnetPath = "" }).StartCommand : "";

    /// <summary>监听端口及地址。</summary>
    public string Listen => string.IsNullOrEmpty(Current?.ListenUrl) ? App.Translate("沿用应用设置") : Current.ListenUrl;

    /// <summary>未配置 HTTP 探测时使用 systemd 状态。</summary>
    public string HealthText => string.IsNullOrEmpty(Current?.HealthUrl) ? App.Translate("SystemdStatus") : Current.HealthUrl;

    /// <summary>未信任目标时说明首次核验要求。</summary>
    public string Fingerprint => string.IsNullOrEmpty(Current?.Pin) ? App.Translate("TestSSHVerifySHA256") : Current.Pin;

    /// <summary>目标的预检报告。</summary>
    public string StatusReport => pendingPreflight != null
        ? App.Translate("PreflightWillStartWhenCurrentTask")
        : Current?.Report ?? App.Translate("尚未检查");

    /// <summary>仅展示当前服务器的有效结果，等待任务完成时不复用旧卡片。</summary>
    public IReadOnlyList<PreflightResult> PreflightItems => ReportVisible && pendingPreflight == null ? Current!.CheckResults : [];

    /// <summary>报告、等待提示和卡片列表始终一起刷新。</summary>
    void NotifyPreflight()
    {
        OnPropertyChanged(nameof(StatusReport));
        OnPropertyChanged(nameof(PreflightItems));
    }

    /// <summary>服务作用域和启动策略。</summary>
    public string ServiceMode => (Current?.UserService == true ? App.Translate("用户级") : App.Translate("系统级")) + (Current?.Enable == true ? App.Translate("Enabled") : App.Translate("Manual"))
        + (Current?.RestartPolicy switch
        {
            "always" => App.Translate("AlwaysRestart"),
            "on-failure" => App.Translate("RestartFailure"),
            _ => App.Translate("NoAutomaticRestart")
        });

    /// <summary>当前页签序号。</summary>
    public int Tab
    {
        get => GetProperty(() => Tab);
        private set => SetProperty(() => Tab, value);
    }

    /// <summary>显示目标详情。</summary>
    public bool InfoVisible => Tab == 0 && HasConnection(Current);

    /// <summary>显示资源页。</summary>
    public bool MonitorVisible => Tab == 1 && Current != null;

    /// <summary>显示预检页。</summary>
    public bool ReportVisible => Tab == 2 && HasConnection(Current);

    /// <summary>显示版本记录。</summary>
    public bool VersionsVisible => Tab == 4 && HasConnection(Current);

    /// <summary>显示未选择提示。</summary>
    public bool NoTarget => Current == null;

    /// <summary>是否有可操作目标。</summary>
    public bool CanAct => Current != null;

    /// <summary>是否没有匹配服务器。</summary>
    public bool Empty => resultCount == 0 && ServerEntries.Count == 0;

    /// <summary>页码和筛选数量。</summary>
    public string PageText => TreeMode ? App.Format("ServersProjectsFormat", resultCount, roots.Count)
        : App.Format("ServerPagination", resultCount, page + 1, Math.Max(1, (resultCount + 19) / 20));

    /// <summary>是否正在实时查看。</summary>
    public bool Watching => watching.Count > 0;

    /// <summary>实时查看停止按钮文本。</summary>
    public string WatchText => App.Format("StopWatchingFormat", watching.Count);

    /// <summary>窗口标题。</summary>
    public string Caption => "Snet.Deploy    /    " + App.Translate("UbuntuDeployment");

    /// <summary>客户端版本。</summary>
    public string Version => "Snet.Deploy   v" + typeof(MainWindowModel).Assembly.GetName().Version!.ToString(3);

    /// <summary>当前会话模式。</summary>
    public string Session => preview ? App.Translate("离线演示") : "SSH   /   SFTP   /   systemd";

    /// <summary>确定可部署的项目范围。</summary>
    /// <returns>属于当前项目范围的全部服务器。</returns>
    IEnumerable<Target> Visible() => items.Where(t => project.Length == 0 || t.Project == project);

    /// <summary>仅对列表应用搜索。</summary>
    /// <returns>匹配当前项目及搜索词的服务器。</returns>
    private IEnumerable<Target> Filter()
    {
        string term = Query;
        return term.Length == 0 ? Visible() : Visible().Where(target => ServerGroups.Matches(target, term));
    }

    /// <summary>语言切换后重新生成本地化文本，保留运行任务。</summary>
    public void Relocalize()
    {
        if (closing)
            return;
        replacingProjects = true;
        try
        {
            Projects = ProjectScope.Create(items);
            OnPropertyChanged(nameof(Projects));
            OnPropertyChanged(nameof(Project));
        }
        finally { replacingProjects = false; }
        foreach (var row in rows)
            row.Update();
        foreach (var node in nodes.Values)
            node.Relocalize();
        SyncPackages();
        foreach (var row in PackageRows)
            row.RefreshVersionLabel();
        // 健康包不需要重新解析 ZIP。失败项重新取本地诊断，更新后台产生的错误文案。
        if (PackageRows.Any(row => row.HasSourceProblem))
            RefreshPackageSources();
        // 不可变记录的标签由当前语言计算，替换展示集合使已生成的卡片重新绑定。
        if (ReleaseItems.Count > 0)
            ReleaseItems = ReleaseItems.Select(item => item with { }).ToArray();
        if (Current is { CheckResults.Count: > 0 } current)
            current.CheckResults = current.CheckResults.Select(item => item with { }).ToArray();
        quickCommands?.Relocalize();
        Terminal?.Relocalize();
        Files?.Relocalize();
        RelocalizeNetwork();
        OnPropertyChanged(string.Empty);
    }

    /// <summary>配置变化后同步项目、分页和选择。</summary>
    void Refresh()
    {
        SyncConnections();
        if (!items.Any(t => t.Project == project))
            project = "";
        Projects = ProjectScope.Create(items);
        OnPropertyChanged(nameof(FirstRun));
        OnPropertyChanged(nameof(HasServers));
        OnPropertyChanged(nameof(Projects));
        OnPropertyChanged(nameof(Project));
        RefreshRows(forceSelection: true);
    }

    /// <summary>按需生成可见行，状态变化时保留行实例。</summary>
    /// <param name="forceSelection">是否同步重建所选服务器详情。</param>
    void RefreshRows(bool forceSelection = false)
    {
        var filtered = Filter().ToArray();
        resultCount = filtered.Length;
        page = Math.Clamp(page, 0, Math.Max(0, (resultCount - 1) / 20));
        rows = (TreeMode ? filtered : filtered.Skip(page * 20).Take(20)).Select(t => new ServerRowViewModel(t, this)).ToArray();
        RebuildGroups();
        // 过滤或翻页后只允许操作当前页可见的服务器，空结果不保留隐形目标。
        var visibleTarget = SelectedRow?.Server ?? rows.FirstOrDefault()?.Server;
        if (forceSelection || !ReferenceEquals(Current, visibleTarget))
            Select(visibleTarget);
        OnPropertyChanged(nameof(Rows));
        OnPropertyChanged(nameof(SelectedRow));
        OnPropertyChanged(nameof(PageText));
        OnPropertyChanged(nameof(Summary));
        OnPropertyChanged(nameof(Empty));
    }

    /// <summary>切换查询结果页。</summary>
    /// <param name="delta">相对当前页的偏移量。</param>
    void ChangePage(int delta)
    {
        if (TreeMode)
            return;
        page += delta;
        RefreshRows();
    }

    /// <summary>编辑共享发布策略，确认后保存，取消时保留原值和当前服务器页签。</summary>
    void EditRollout()
    {
        if (!preview && !Writable())
            return;
        var editor = new RolloutEditorViewModel(Visible().Count(), ParallelLimit, StopAfterFailure,
            AutoCleanBackups, BackupRetentionCount) { TransferMode = releaseMode };
        if (!dialogs.EditRollout(editor))
            return;
        ParallelLimit = editor.ParallelLimit;
        StopAfterFailure = editor.StopAfterFailure;
        releaseMode = editor.TransferMode;
        AutoCleanBackups = editor.AutoCleanBackups;
        BackupRetentionCount = editor.BackupRetentionCount;
        QueuePreferences();
    }

    /// <summary>仅更新对应行的状态绑定。</summary>
    /// <param name="t">状态发生变化的主机。</param>
    void UpdateRow(Target t)
    {
        rows.FirstOrDefault(row => ReferenceEquals(t, row.Server))?.Update();
        OnPropertyChanged(nameof(Summary));
    }

    /// <summary>更新实时查看的独立停止入口。</summary>
    void UpdateWatching()
    {
        OnPropertyChanged(nameof(Watching));
        OnPropertyChanged(nameof(WatchText));
    }

    /// <summary>只接受当前页的行命令，先同步选中项，再由按钮处理本行任务。</summary>
    /// <param name="row">按钮绑定的行实例，筛选或翻页后旧实例失效。</param>
    /// <param name="testConnection">即将重新验证连接时，等待认证完成后再加载对应页。</param>
    /// <returns>当前行仍有效且可以继续派发命令时返回真。</returns>
    internal bool SelectActionRow(ServerRowViewModel row, bool testConnection = false)
    {
        if (closing || !rows.Contains(row) || TreeMode && !ServerEntries.Contains(row))
            return false;
        if (!ReferenceEquals(Current, row.Server))
        {
            // 自动预检与行命令共用服务器任务锁，不能抢在按钮前启动。连接及部署成功后会按需刷新。
            bool connecting = testConnection && !preview && !readOnly && row.Server.Approved && row.CanTest;
            Select(row.Server, deferLoad: connecting || Tab == 2);
        }
        return true;
    }

    /// <summary>选择服务器并同步采样生命周期。</summary>
    /// <param name="t">待选中的主机，无结果时为空。</param>
    /// <param name="tab">要打开的页签编号，空值保留当前页。</param>
    /// <param name="deferLoad">只切换详情绑定，不抢先启动即将由行操作接管的请求。</param>
    void Select(Target? t, int? tab = null, bool deferLoad = false)
    {
        Current = t;
        if (filterLog)
            RefreshActivity();
        SyncPackages();
        OnPropertyChanged(nameof(SelectedRow));
        OnPropertyChanged(nameof(ServerIndex));
        ShowTab(tab ?? Tab, deferLoad: deferLoad);
    }

    /// <summary>切换详情页签并释放之前的采样任务。</summary>
    /// <param name="index">目标页签编号。</param>
    /// <param name="installer">仅通过文件页安装入口传递的命令草稿。</param>
    /// <param name="deferLoad">清理原主机的资源后，暂缓新页签的自动请求。</param>
    void ShowTab(int index, RemoteInstaller? installer = null, bool deferLoad = false)
    {
        CancelSnapshot();
        pendingPreflight = null;
        CancelVersionRead();
        CancelNetworkRead();
        if (index != 6 || !ReferenceEquals(Files?.Server, Current))
            HideFiles();
        UiCancellation.Request(monitoring);
        MonitorPaused = false;
        Tab = index;
        NotifyDetails();
        if (deferLoad)
            return;
        ResumeServerTools(installer);
        if (ReportVisible)
            StartPreflight(Current!);
        if (VersionsVisible)
            _ = LoadVersionsAsync(Current!);
        if (InfoVisible && Current?.Snapshot == null)
            _ = RefreshSnapshotAsync();
        if (MonitorVisible)
            _ = RunGuardedAsync(() => MonitorAsync(Current!));
    }

    /// <summary>更新依赖服务器选择的绑定。</summary>
    void NotifyDetails()
    {
        OnPropertyChanged(nameof(CurrentStage));
        OnPropertyChanged(nameof(HealthText));
        OnPropertyChanged(nameof(Fingerprint));
        OnPropertyChanged(nameof(Endpoint));
        OnPropertyChanged(nameof(StartCommand));
        OnPropertyChanged(nameof(Listen));
        NotifyPreflight();
        OnPropertyChanged(nameof(VersionText));
        OnPropertyChanged(nameof(ServiceMode));
        OnPropertyChanged(nameof(CurrentName));
        NotifySnapshot();
        NotifyConnection();
        OnPropertyChanged(nameof(InfoVisible));
        OnPropertyChanged(nameof(NoTarget));
        OnPropertyChanged(nameof(CanAct));
        OnPropertyChanged(nameof(MonitorVisible));
        OnPropertyChanged(nameof(ReportVisible));
        OnPropertyChanged(nameof(VersionsVisible));
        // 仅包配置变更时绑定新目标，保留当前 SSH 通道和正在执行的命令。
        if (Terminal != null && (!TerminalVisible || !Terminal.TryRebind(Current!)))
            CloseTerminal();
        if (!FilesVisible)
            HideFiles();
        OnPropertyChanged(nameof(FilesVisible));
        if (!NetworkVisible)
            CancelNetworkRead();
        OnPropertyChanged(nameof(NetworkVisible));
        OnPropertyChanged(nameof(TerminalVisible));
    }

    /// <summary>拒绝演示模式及读取失败后的写入。</summary>
    /// <returns>允许修改配置或运行远端操作时返回真。</returns>
    bool Writable()
    {
        if (!preview && !readOnly)
            return true;
        Log(App.Translate("当前为只读模式"));
        return false;
    }

    /// <summary>统一处理异步命令的异常。</summary>
    /// <param name="work">由工作台接管异常与取消处理的异步操作。</param>
    /// <returns>操作完成并处理诊断后的任务。</returns>
    async Task RunGuardedAsync(Func<Task> work)
    {
        try
        {
            await work();
        }
        catch (OperationCanceledException) { Log(App.Translate("已取消"), "Warn"); }
        catch (Exception error) { Log(error.Message, "Error"); }
    }

    /// <summary>响应消息队列批量刷新和清空事件。</summary>
    /// <param name="sender">Snet 消息队列。</param>
    /// <param name="e">本轮批量刷新事件。</param>
    /// <returns>界面日志刷新完成的任务。</returns>
    Task ReceiveLogAsync(object? sender, EventInfoResult e)
    {
        if (!closing && follow)
            RefreshActivity();
        return Task.CompletedTask;
    }

    /// <summary>关闭前等待部署和管理命令完成取消。</summary>
    /// <param name="pendingViewSave">仅剩工作台、分组或快捷命令偏好正在写入时，返回可等待的保存任务。</param>
    /// <returns>没有待保存数据及执行中任务时返回真。</returns>
    public bool CanClose(out Task<bool>? pendingViewSave)
    {
        pendingViewSave = null;
        if (active.Count == 0 && batch == null && reservations.Count == 0)
        {
            // 上传互斥已释放时，文件页可能还在回收未使用的断点并写入目录历史。
            if (!LocalFilesBusy)
            {
                var preferences = FlushPreferencesAsync();
                if (!preferences.IsCompleted)
                    pendingViewSave = preferences;
                else if (!savingServerView.IsCompleted)
                    pendingViewSave = savingServerView;
                else if (quickCommands?.Saving == true)
                    pendingViewSave = quickCommands.FlushAsync();
                return pendingViewSave == null;
            }
            Log(App.Translate("LocalFileOperationsProgressCloseAgain"));
            return false;
        }
        foreach (var server in active.Keys.ToArray())
            if (browsers.TryGetValue(server, out var browser))
                browser.RequestPause();
        StopAll();
        Log(App.Translate("CancellingCloseAgainShortly"));
        return false;
    }

    /// <summary>取消采样并释放会话资源。</summary>
    public void Dispose()
    {
        if (closing)
            return;
        closing = true;
        StopTrayNotices();
        preferenceTimer?.Stop();
        UiCancellation.Request(sourceWatch);
        foreach (var watch in heartbeats.Values.ToArray())
            StopHeartbeat(watch.Server);
        UiCancellation.Request(monitoring);
        CancelSnapshot();
        CancelVersionRead();
        CancelNetworkRead();
        CloseTerminal();
        HideFiles();
        uiMessage.OnInfoEventAsync -= ReceiveLogAsync;
        uiMessage.Dispose();
        UiCancellation.Request(lifetime);
        _ = lifetime.DisposeAsync();
    }
}
