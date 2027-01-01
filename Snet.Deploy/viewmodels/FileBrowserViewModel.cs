using MaterialDesignThemes.Wpf;
using System.Windows.Threading;

namespace Snet.Deploy;

/// <summary>单机文件工作区。目录读取随页签取消，写入和传输由工作台统一管理。</summary>
internal sealed partial class FileBrowserViewModel : BindNotify
{
    Target target;
    readonly bool preview;
    readonly IDesktopDialogs desktop;
    readonly FileDialogs dialogs = new();
    readonly Func<Target, TargetState, Func<CancellationToken, Task<string>>, CancellationToken, Task<bool>> operate;
    readonly Action<Target, string> log;
    readonly Action<Target> disconnected;
    readonly Action<FileBrowserViewModel, RemoteInstaller>? prepareInstall;
    readonly Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
    readonly string historyFile;
    readonly string? transferOwner;
    DirectoryHistory history = new();
    // 最近访问会去重，前进和后退则需要保留同一会话中往返访问的顺序。
    readonly List<string> visitedDirectories = [];
    int directoryIndex = -1;
    // 一个请求可以在回收旧连接时立即开始。快速连续点击只保留最新的等待者。
    readonly SemaphoreSlim readSlots = new(2, 2);
    UiCancellation? read;
    CancellationTokenSource? filter;
    int navigationVersion;
    int pendingSaves;
    RemoteListing? listing;
    RemoteFiles? idleBrowser;
    string? home;
    Guid viewedPackage;
    string? pendingSidebarMode;
    bool visible;
    bool changing;
    bool loadingHistory;
    bool historyWritable;

    /// <summary>创建与已核验连接绑定的浏览器。</summary>
    /// <param name="target">选中的服务器。</param>
    /// <param name="preview">演示会话禁止真实网络读写和配置落盘。</param>
    /// <param name="desktop">确认和剪贴板服务。</param>
    /// <param name="operate">单机操作互斥入口。</param>
    /// <param name="log">运行日志。</param>
    /// <param name="disconnected">连接失效回调。</param>
    /// <param name="transferOwner">同一账号已有文件工作区时，提示在哪一行恢复原任务。</param>
    /// <param name="prepareInstall">将用户选中的安装文件交给同一服务器的命令台核对。</param>
    public FileBrowserViewModel(Target target, bool preview, IDesktopDialogs desktop,
        Func<Target, TargetState, Func<CancellationToken, Task<string>>, CancellationToken, Task<bool>> operate,
        Action<Target, string> log, Action<Target> disconnected, string? transferOwner = null,
        Action<FileBrowserViewModel, RemoteInstaller>? prepareInstall = null)
    {
        this.target = target;
        this.preview = preview;
        this.desktop = desktop;
        this.operate = operate;
        this.log = log;
        this.disconnected = disconnected;
        this.prepareInstall = prepareInstall;
        this.transferOwner = transferOwner;
        historyFile = DirectoryHistory.StorePath(target);
        journal = new TransferJournal(target);
        BrowseCommand = new AsyncRelayCommand<string>(BrowseAsync, _ => !changing, AsyncRelayCommandOptions.AllowConcurrentExecutions);
        SelectDiskCommand = new AsyncRelayCommand<DiskNode>(SelectDiskAsync, AsyncRelayCommandOptions.AllowConcurrentExecutions);
        DiskCommand = new AsyncRelayCommand<string>(DiskActionAsync);
        ActionCommand = new AsyncRelayCommand<string>(action => ActAsync(action, Selected));
        MenuCommand = new AsyncRelayCommand<string>(action => ActAsync(action, MenuEntry));
        QueueCommand = new RelayCommand<string>(ManageQueue);
        UploadCommand = new AsyncRelayCommand(StartAsync, () => CanUpload);
        RemoveCommand = new AsyncRelayCommand<TransferRowViewModel>(RemoveAsync);
        if (preview)
        {
            home = "/home/deploy";
            Queue.Add(new(@"D:\Publish\assets", true));
            Queue.Add(new(@"D:\Publish\model.json", false, 12552));
            Queue.Add(new(@"D:\Publish\labels.txt", false, 4230));
            history.Stars.AddRange([home, "/opt/snet", "/var/log"]);
            RememberUpload(Queue[1], "/opt/snet/monitor/config", new TransferResult(1, 0, ""));
        }
    }

    /// <summary>当前包对应的执行目标。传输时由工作台锁定服务器。</summary>
    public Target Server => target;

    /// <summary>在相同服务器切换执行包时复用现有浏览会话。</summary>
    /// <param name="next">切换包后的同一服务器。</param>
    /// <returns>仅服务器会话、用户、地址和指纹全部一致时允许复用。</returns>
    public bool Rebind(Target next)
    {
        if (Running || changing || target.SessionId != next.SessionId || DirectoryHistory.StorePath(next) != historyFile)
            return false;
        target = next;
        if (visible)
            viewedPackage = next.ActivePackageId;
        return true;
    }

    /// <summary>连接发生变更后拒绝复用原主机的待传文件和选择。</summary>
    public bool MatchesServer => DirectoryHistory.StorePath(target) == historyFile;

    /// <summary>识别已打开的同身份队列，包含还在恢复中的任务及当前会话新建的传输。</summary>
    /// <param name="identity">待进入主机的目录偏好路径，与断点身份使用同一摘要。</param>
    /// <returns>使用相同断点目录且仍属于原连接时为真。</returns>
    internal bool OwnsTransfers(string identity) => historyFile == identity && MatchesServer;

    /// <summary>地址栏跳转、前进后退、刷新、返回上级和侧栏切换。</summary>
    public IAsyncRelayCommand<string> BrowseCommand { get; }

    /// <summary>对当前目录或显式选择的条目执行操作。</summary>
    public IAsyncRelayCommand<string> ActionCommand { get; }

    /// <summary>右键使用点击的条目，不改变已选择的上传目录。</summary>
    public IAsyncRelayCommand<string> MenuCommand { get; }

    /// <summary>正在编辑的绝对路径。只有成功进入后才会更改目标。</summary>
    public string Address
    {
        get => GetProperty(() => Address) ?? "";
        set { SetProperty(() => Address, value); UpdateActions(); }
    }

    /// <summary>当前目录内的筛选关键字。</summary>
    public string Query
    {
        get => GetProperty(() => Query) ?? "";
        set
        {
            if (value == Query)
                return;
            SetProperty(() => Query, value);
            _ = FilterAsync(true);
        }
    }

    /// <summary>已加载的目录，未连接时为空。</summary>
    public string CurrentPath => listing?.Path ?? "";

    /// <summary>上传的实际目标。单击选中子目录，双击进入。</summary>
    public string Destination => Selected is { IsDirectory: true, IsLink: false } folder ? folder.Path : CurrentPath;

    /// <summary>当前选中的远程条目。</summary>
    public RemoteEntry? Selected
    {
        get => GetProperty(() => Selected);
        set
        {
            SetProperty(() => Selected, value);
            OnPropertyChanged(nameof(Destination));
            OnPropertyChanged(nameof(TargetPath));
            OnPropertyChanged(nameof(FreeText));
            OnPropertyChanged(nameof(TargetDisk));
        }
    }

    /// <summary>用于虚拟列表的筛选结果。</summary>
    public RemoteEntry[] Entries { get; private set; } = [];

    /// <summary>远程目录树、收藏或最近访问路径。</summary>
    public DirectoryShortcut[] Shortcuts { get; private set; } = [];

    /// <summary>当前访问的目录是否已收藏。</summary>
    public bool Starred => history.Stars.Contains(CurrentPath);

    /// <summary>侧栏当前模式。</summary>
    public string Group => history.SidebarMode;

    /// <summary>未核验连接、未提交地址、请求中或离开页面时禁止写入。</summary>
    public bool Ready => visible && target.SshVerified && !changing && read == null && filter == null &&
        listing != null && Address == CurrentPath && !Running;

    /// <summary>关闭窗口前等待已提交的本地记录写入或清理完成。</summary>
    internal bool SavingFiles => pendingSaves != 0 || pendingSidebarMode != null || removing;

    /// <summary>当前选择能否重命名或删除。</summary>
    public bool CanChangeSelected => Ready && MenuEntry is { IsLink: false } entry && RemotePath.CanModify(entry.Path);

    /// <summary>始终按页脚的目标目录显示容量。传输时即使浏览其它磁盘也不会显示错盘。</summary>
    public string FreeText
    {
        get
        {
            var path = TargetPath;
            var mount = TargetDisk;
            var reported = path == CurrentPath ? listing?.FreeBytes : null;
            var bytes = listingNewer ? reported ?? mount?.Volume?.Available : mount?.Volume?.Available ?? reported;
            return bytes.HasValue ? App.Format("AvailableSpaceFormat", SizeText(bytes.Value)) : "";
        }
    }

    /// <summary>加载和空目录状态。</summary>
    public string EmptyText => read != null || filter != null ? App.Translate("LoadingDirectory") :
        Entries.Length != 0 ? "" : Query.Length > 0 ? App.Translate("没有匹配项") :
        listing == null ? "" : App.Translate("此目录为空");

    /// <summary>地址或传输操作失败时展示具体原因。</summary>
    public string Message
    {
        get => localMessage?.Invoke() ?? field ?? "";
        private set
        {
            localMessage = null;
            field = value;
            OnPropertyChanged(nameof(Message));
        }
    }

    Func<string>? localMessage;

    /// <summary>更新文件面板的内置提示，切换语言时不重新读取目录或传输文件。</summary>
    /// <param name="text">仅根据当前语言生成提示的函数。</param>
    void SetLocalMessage(Func<string> text)
    {
        localMessage = text;
        OnPropertyChanged(nameof(Message));
    }

    /// <summary>进入文件页时重新获取当前目录，不复用其他服务器的列表。</summary>
    /// <returns>本次加载完成的任务。</returns>
    public async Task ShowAsync()
    {
        if (!target.SshVerified || !MatchesServer)
            return;
        visible = true;
        RefreshDisks();
        var currentVisit = ++navigationVersion;
        if (!preview)
        {
            await (restore ??= RestoreAsync());
            if (!visible || !MatchesServer)
                return;
        }
        Relocalize();
        // 还原期间用户可能已主动打开目录或切换包，不用初始路径覆盖该请求。
        if (currentVisit != navigationVersion)
            return;
        if (Running || target.ActivePackageId == Guid.Empty || listing != null && viewedPackage == target.ActivePackageId)
            await ReadAsync(listing?.Path);
        else
        {
            viewedPackage = target.ActivePackageId;
            await ReadAsync(target.Folder, true, true);
        }
    }

    /// <summary>首次访问时按顺序恢复目录偏好和断点，同一会话重入共用一次读取。</summary>
    /// <returns>队列可供本次浏览使用时完成。</returns>
    async Task RestoreAsync()
    {
        loadingHistory = true;
        try
        {
            history = await DirectoryHistory.LoadAsync(historyFile);
            historyWritable = true;
            // 读取期间的手动切换优先，先合并原收藏和上传记录，再保存最终选择。
            if (pendingSidebarMode != null && pendingSidebarMode != history.SidebarMode)
            {
                history.SidebarMode = pendingSidebarMode;
                _ = SaveHistoryAsync();
            }
        }
        catch (Exception ex) { log(target, ex.Message); }
        finally
        {
            loadingHistory = false;
            pendingSidebarMode = null;
        }
        if (transferOwner == null)
            await LoadPausedAsync();
        else
            log(target, App.Format("PreviousTransfersSSHAccountBelongResumeFormat", transferOwner));
    }

    /// <summary>停止未完成的目录请求，避免旧请求覆盖新选择。</summary>
    public void Hide()
    {
        visible = false;
        UiCancellation.Request(diskRead);
        diskRead = null;
        Detail = null;
        DiskRows = [];
        diskFailed = diskLoading = false;
        activeDisk = null;
        OnPropertyChanged(nameof(DiskRows));
        OnPropertyChanged(nameof(DiskCurrent));
        OnPropertyChanged(nameof(DiskStale));
        OnPropertyChanged(nameof(DiskStatus));
        UiCancellation.Request(read);
        filter?.Cancel();
        read = null;
        if (idleBrowser != null)
        {
            var browser = idleBrowser;
            idleBrowser = null;
            _ = ReleaseAsync(browser);
        }
        Selected = null;
        UpdateActions();
    }

    /// <summary>断线时先声明保留分片，再中断阻塞中的传输。清空远程快照，重连仅恢复浏览，不自动续传。</summary>
    internal void Disconnect()
    {
        RequestPause();
        UiCancellation.Request(transfer);
        Hide();
        MenuEntry = null;
        listing = null;
        Address = "";
        SetEntries([]);
        OnPropertyChanged(nameof(CurrentPath));
        OnPropertyChanged(nameof(Destination));
        OnPropertyChanged(nameof(TargetPath));
        OnPropertyChanged(nameof(FreeText));
    }

    /// <summary>处理地址栏和目录导航命令。</summary>
    /// <param name="action">按钮动作或侧栏中的完整路径。</param>
    /// <returns>同步界面或完成异步跳转的任务。</returns>
    public async Task BrowseAsync(string? action)
    {
        if (!visible || !target.SshVerified || changing || action == null || !MatchesServer)
            return;
        switch (action)
        {
            case "back" or "forward":
                var index = directoryIndex + (action == "back" ? -1 : 1);
                if (read == null && index >= 0 && index < visitedDirectories.Count)
                    await ReadAsync(visitedDirectories[index], visitIndex: index);
                return;
            case string mode when DirectoryHistory.IsSidebarMode(mode):
                if (loadingHistory)
                    pendingSidebarMode = mode;
                if (Group != mode)
                {
                    history.SidebarMode = mode;
                    RefreshShortcuts();
                    await SaveHistoryAsync();
                }
                return;
            case "refresh":
                RefreshDisks();
                break;
            case "star":
                if (listing != null)
                    ToggleStar(CurrentPath);
                return;
            case "open" when Selected is not { IsDirectory: true, IsLink: false }: return;
        }
        var path = action switch
        {
            "go" => Address,
            "home" => home,
            "up" => listing == null ? home : RemotePath.Parent(CurrentPath),
            "refresh" => listing?.Path,
            "open" => Selected!.Path,
            _ => action
        };
        await ReadAsync(path);
    }

    /// <summary>仅在成功读取目录后移动历史位置。后退后访问新目录会替换前进分支，刷新不改变历史。</summary>
    /// <param name="path">服务器返回的规范化目录。</param>
    /// <param name="visitIndex">前进或后退的目标位置，普通访问时为空。</param>
    void RecordVisit(string path, int? visitIndex)
    {
        if (visitIndex is int index)
        {
            directoryIndex = index;
            return;
        }
        if (directoryIndex >= 0 && visitedDirectories[directoryIndex] == path)
            return;
        visitedDirectories.RemoveRange(directoryIndex + 1, visitedDirectories.Count - directoryIndex - 1);
        visitedDirectories.Add(path);
        if (visitedDirectories.Count > 100)
            visitedDirectories.RemoveAt(0);
        directoryIndex = visitedDirectories.Count - 1;
    }

    /// <summary>离开文件页后释放空闲通道，正在读取的请求由其自身清理。</summary>
    /// <param name="browser">由调用者移交的浏览通道。</param>
    /// <returns>释放连接和认证资源的任务。</returns>
    async Task ReleaseAsync(RemoteFiles browser)
    {
        try { await browser.DisposeAsync(); }
        catch (Exception ex) { if (visible) log(target, ex.Message); }
    }

    /// <summary>定位已有路径。目标缺失时不更改当前位置、筛选和上传选择。</summary>
    /// <param name="directory">候选目标目录。</param>
    /// <returns>验证并读取现有目录的任务，不会创建文件夹。</returns>
    public async Task LocateAsync(string directory)
    {
        if (!visible || !target.SshVerified || changing || !MatchesServer)
            return;
        await ReadAsync(directory, true);
    }

    /// <summary>在同一文件页复用空闲通道，取消或重入的读取不会共用正在工作的连接。</summary>
    /// <param name="path">绝对目录，首次使用服务器返回的主目录。</param>
    /// <param name="locating">自动联动时先确认存在，失败不清空当前有效内容。</param>
    /// <param name="entering">刚进入页签时即使指定包不存在也刷新旧位置或登录主目录。</param>
    /// <param name="visitIndex">沿当前服务器的浏览历史跳转时指定目标位置。</param>
    /// <returns>读取任务。</returns>
    async Task ReadAsync(string? path, bool locating = false, bool entering = false, int? visitIndex = null)
    {
        navigationVersion++;
        UiCancellation.Request(read);
        await using var source = new UiCancellation();
        read = source;
        if (!locating)
        {
            Message = "";
            if (!visitIndex.HasValue)
                Selected = null;
        }
        UpdateActions();
        bool failedConnection = false;
        bool acquired = false;
        try
        {
            if (restore is { IsCompleted: false })
                await restore.WaitAsync(source.Token);
            await readSlots.WaitAsync(source.Token);
            acquired = true;
            source.Token.ThrowIfCancellationRequested();
            if (path != null)
                path = RemotePath.Normalize(path);
            RemoteListing result;
            if (preview)
            {
                if (locating && path != null && !DemoExists(path))
                {
                    if (listing != null && !entering)
                        return;
                    path = listing?.Path ?? home;
                }
                result = DemoListing(path ?? home!);
            }
            else
            {
                for (var attempt = 0; ; attempt++)
                {
                    source.Token.ThrowIfCancellationRequested();
                    if (read != source || !visible || !MatchesServer)
                        return;
                    var remote = idleBrowser ?? new RemoteFiles(target);
                    idleBrowser = null;
                    bool reusable = false;
                    try
                    {
                        var login = await remote.OpenAsync(source.Token);
                        source.Token.ThrowIfCancellationRequested();
                        home = login;
                        try
                        {
                            result = await remote.ListAsync(path ?? home, source.Token);
                        }
                        catch (Exception ex) when (locating && ex is DirectoryNotFoundException or
                            Renci.SshNet.Common.SftpPathNotFoundException or InvalidDataException)
                        {
                            if (listing != null && !entering)
                                return;
                            path = listing?.Path ?? home;
                            result = await remote.ListAsync(path, source.Token);
                        }
                        if (!Running)
                            await MeasureInterruptedAsync(remote, source.Token);
                        reusable = true;
                        break;
                    }
                    catch (Exception ex) when (attempt == 0 && !source.IsCancellationRequested &&
                        ex is TimeoutException or Renci.SshNet.Common.SshOperationTimeoutException)
                    {
                        // 只重试本次目录查询。超时的通道即使 IsConnected 尚未变更也必须丢弃。
                        SetLocalMessage(static () => App.Translate("DirectoryReadTimedOutReconnecting"));
                    }
                    catch
                    {
                        failedConnection = !remote.IsConnected;
                        throw;
                    }
                    finally
                    {
                        if (reusable && visible && read == source && remote.IsConnected && !source.IsCancellationRequested)
                            idleBrowser = remote;
                        else
                            await ReleaseAsync(remote);
                    }
                    await Task.Delay(500, source.Token);
                }
            }
            if (read != source || !visible || !MatchesServer)
                return;
            Message = "";
            RecordVisit(result.Path, visitIndex);
            if (locating || listing?.Path != result.Path)
                SetProperty(() => Query, "");
            listing = result;
            listingNewer = true;
            SyncDiskSelection();
            Address = result.Path;
            if (history.Recent.FirstOrDefault() != result.Path)
            {
                history.Recent.Remove(result.Path);
                history.Recent.Insert(0, result.Path);
                if (history.Recent.Count > 12)
                    history.Recent.RemoveAt(12);
                _ = SaveHistoryAsync();
            }
            OnPropertyChanged(nameof(CurrentPath));
            OnPropertyChanged(nameof(FreeText));
            OnPropertyChanged(nameof(TargetPath));
            await FilterAsync();
        }
        catch (Exception ex)
        {
            if (read != source || source.IsCancellationRequested)
                return;
            if (listing != null && listing.Path == path)
            {
                listing = null;
                SyncDiskSelection();
                await FilterAsync();
                OnPropertyChanged(nameof(CurrentPath));
                OnPropertyChanged(nameof(FreeText));
            }
            Address = CurrentPath;
            Report(ex.Message);
            // 浏览和传输使用不同通道。上传仍在运行时保留队列和暂停入口，由传输通道判断自身连接。
            if (failedConnection && !Running)
                disconnected(target);
        }
        finally
        {
            if (acquired)
                readSlots.Release();
            if (read == source)
            {
                read = null;
                UpdateActions();
            }
        }
    }

    /// <summary>小目录即时显示。大目录只在后台筛选快照，输入变化或切页时丢弃过期结果。</summary>
    /// <param name="typing">连续输入时合并大目录的多次搜索。</param>
    /// <returns>将仍然有效的结果交还给界面线程。</returns>
    async Task FilterAsync(bool typing = false)
    {
        filter?.Cancel();
        Selected = null;
        var snapshot = listing;
        var query = Query;
        if (snapshot == null || snapshot.Entries.Length <= 512)
        {
            filter = null;
            SetEntries(snapshot?.Filter(query, CancellationToken.None) ?? []);
            UpdateActions();
            return;
        }
        using var current = new CancellationTokenSource();
        filter = current;
        SetEntries([]);
        UpdateActions();
        try
        {
            if (typing && query.Length != 0)
                await Task.Delay(120, current.Token);
            var entries = await Task.Run(() => snapshot.Filter(query, current.Token), current.Token);
            if (!current.IsCancellationRequested && visible && snapshot == listing)
                SetEntries(entries);
        }
        catch (OperationCanceledException) when (current.IsCancellationRequested) { }
        catch (Exception error) { if (visible && !current.IsCancellationRequested) Report(error.Message); }
        finally
        {
            if (filter == current)
            {
                filter = null;
                UpdateActions();
            }
        }
    }

    /// <summary>将列表和目录树一起替换，避免逐项通知造成界面阻塞。</summary>
    /// <param name="entries">仅包含可见条目的目录快照。</param>
    void SetEntries(RemoteEntry[] entries)
    {
        Entries = entries;
        OnPropertyChanged(nameof(Entries));
        OnPropertyChanged(nameof(EmptyText));
        RefreshShortcuts();
    }

    /// <summary>构建当前分支和可进入的下一级。同级目录只在右侧按需虚拟化显示。</summary>
    void RefreshShortcuts()
    {
        var rows = new List<DirectoryShortcut>();
        if (Group == "tree")
        {
            var path = "/";
            var depth = 0;
            rows.Add(new(path, App.Translate("Root"), PackIconKind.Harddisk, new(), CurrentPath == path));
            foreach (var name in CurrentPath.Split('/', StringSplitOptions.RemoveEmptyEntries))
            {
                path = RemotePath.Child(path, name);
                rows.Add(new(path, name, PackIconKind.FolderOpenOutline, new(Math.Min(5, ++depth) * 10, 0, 0, 0), path == CurrentPath));
            }
            // 远程列表按目录优先排序，遇到第一个文件就停止，不扫描后面的全部文件。
            foreach (var child in Entries.TakeWhile(entry => entry.IsDirectory).Where(entry => !entry.IsLink).Take(50))
                rows.Add(new(child.Path, child.Name, PackIconKind.FolderOutline, new(Math.Min(5, depth + 1) * 10, 0, 0, 0), false));
        }
        else if (Group != "disks")
        {
            foreach (var path in Group == "stars" ? history.Stars : history.Recent)
                rows.Add(new(path, path, Group == "stars" ? PackIconKind.StarOutline : PackIconKind.History, new(), path == CurrentPath));
        }
        Shortcuts = rows.ToArray();
        OnPropertyChanged(nameof(Shortcuts));
        OnPropertyChanged(nameof(Group));
        OnPropertyChanged(nameof(ShowDisks));
        OnPropertyChanged(nameof(Starred));
    }

    /// <summary>添加或取消指定目录的收藏。</summary>
    /// <param name="path">要标记的远端路径。</param>
    void ToggleStar(string path)
    {
        if (!history.Stars.Remove(path))
            history.Stars.Insert(0, path);
        _ = SaveHistoryAsync();
        RefreshShortcuts();
    }

    /// <summary>保存独立的目录偏好快照，写入失败时保留当前会话内的记录。</summary>
    /// <returns>持久化完成或记录失败原因的任务。</returns>
    async Task SaveHistoryAsync()
    {
        if (!historyWritable)
            return;
        pendingSaves++;
        try { await history.SaveAsync(historyFile); }
        catch (Exception ex)
        {
            historyWritable = false;
            Report(ex.Message);
        }
        finally { pendingSaves--; }
    }

    /// <summary>更新交互状态和队列按钮。</summary>
    void UpdateActions()
    {
        OnPropertyChanged(nameof(Ready));
        OnPropertyChanged(nameof(CanChangeSelected));
        OnPropertyChanged(nameof(EmptyText));
        OnPropertyChanged(nameof(CanUpload));
        OnPropertyChanged(nameof(CanDownload));
        OnPropertyChanged(nameof(CanResume));
        OnPropertyChanged(nameof(HasPaused));
        BrowseCommand.NotifyCanExecuteChanged();
        UploadCommand.NotifyCanExecuteChanged();
    }

    /// <summary>同时提示操作原因并写入当前主机日志。</summary>
    /// <param name="message">具体错误或反馈。</param>
    void Report(string message)
    {
        Message = message;
        log(target, message);
    }

    /// <summary>切换语言时保留目录、选中项与队列。</summary>
    public void Relocalize()
    {
        RefreshShortcuts();
        foreach (var item in DiskRows)
            item.RefreshLanguage();
        foreach (var row in Queue)
            row.Refresh();
        OnPropertyChanged(string.Empty);
        UpdateActions();
    }

    /// <summary>用二进制容量单位显示字节数。</summary>
    /// <param name="bytes">字节数。</param>
    /// <returns>适合列表的紧凑文本。</returns>
    public static string SizeText(long bytes)
    {
        string[] units = ["B", "KiB", "MiB", "GiB", "TiB"];
        int power = 0;
        double value = bytes;
        while (value >= 1024 && power < units.Length - 1)
        {
            value /= 1024;
            power++;
        }
        return $"{value.ToString(power >= 4 ? "0.##" : "0.#")} {units[power]}";
    }
}
