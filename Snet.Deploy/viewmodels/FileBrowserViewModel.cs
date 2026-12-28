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
    readonly Func<Target, string, Func<CancellationToken, Task<string>>, CancellationToken, Task<bool>> operate;
    readonly Action<Target, string> log;
    readonly Action<Target> disconnected;
    readonly Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
    readonly string historyFile;
    DirectoryHistory history = new();
    // 最近访问会去重，前进和后退则需要保留同一会话中往返访问的顺序。
    readonly List<string> visitedDirectories = [];
    int directoryIndex = -1;
    CancellationTokenSource? read;
    RemoteListing? listing;
    RemoteFiles? idleBrowser;
    string? home;
    Guid viewedPackage;
    string group = "tree";
    bool visible;
    bool changing;
    bool historyLoaded;
    bool historyWritable;

    /// <summary>创建与已核验连接绑定的浏览器。</summary>
    /// <param name="target">选中的服务器。</param>
    /// <param name="preview">演示会话禁止真实网络读写和配置落盘。</param>
    /// <param name="desktop">确认和剪贴板服务。</param>
    /// <param name="operate">单机操作互斥入口。</param>
    /// <param name="log">运行日志。</param>
    /// <param name="disconnected">连接失效回调。</param>
    public FileBrowserViewModel(Target target, bool preview, IDesktopDialogs desktop,
        Func<Target, string, Func<CancellationToken, Task<string>>, CancellationToken, Task<bool>> operate,
        Action<Target, string> log, Action<Target> disconnected)
    {
        this.target = target;
        this.preview = preview;
        this.desktop = desktop;
        this.operate = operate;
        this.log = log;
        this.disconnected = disconnected;
        historyFile = DirectoryHistory.StorePath(target);
        journal = new TransferJournal(target);
        BrowseCommand = new AsyncRelayCommand<string>(BrowseAsync, _ => !changing);
        ActionCommand = new AsyncRelayCommand<string>(action => ActAsync(action, Selected));
        MenuCommand = new AsyncRelayCommand<string>(action => ActAsync(action, MenuEntry));
        QueueCommand = new RelayCommand<string>(ManageQueue);
        UploadCommand = new AsyncRelayCommand(StartAsync, () => CanUpload);
        RemoveCommand = new RelayCommand<TransferRowViewModel>(Remove);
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
        set { SetProperty(() => Query, value); Filter(); }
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
        }
    }

    /// <summary>用于虚拟列表的筛选结果。</summary>
    public RemoteEntry[] Entries { get; private set; } = [];

    /// <summary>远程目录树、收藏或最近访问路径。</summary>
    public DirectoryShortcut[] Shortcuts { get; private set; } = [];

    /// <summary>当前访问的目录是否已收藏。</summary>
    public bool Starred => history.Stars.Contains(CurrentPath);

    /// <summary>侧栏当前模式。</summary>
    public string Group => group;

    /// <summary>未提交地址、请求中或离开页面时禁止写入。</summary>
    public bool Ready => visible && !changing && read == null && listing != null && Address == CurrentPath && !Running;

    /// <summary>当前选择能否重命名或删除。</summary>
    public bool CanChangeSelected => Ready && MenuEntry is { IsLink: false } entry && RemotePath.CanModify(entry.Path);

    /// <summary>当前路径所在分区的可用容量。</summary>
    public string FreeText => listing?.FreeBytes is { } bytes ? Translate("可用 ", "Free ") + SizeText(bytes) : "";

    /// <summary>加载和空目录状态。</summary>
    public string EmptyText => read != null ? Translate("正在读取目录…", "Loading directory…") :
        Entries.Length != 0 ? "" : Query.Length > 0 ? Translate("没有匹配项", "No matches") :
        listing == null ? "" : Translate("此目录为空", "This folder is empty");

    /// <summary>地址或传输操作失败时展示具体原因。</summary>
    public string Message
    {
        get => GetProperty(() => Message) ?? "";
        private set => SetProperty(() => Message, value);
    }

    /// <summary>进入文件页时重新获取当前目录，不复用其他服务器的列表。</summary>
    /// <returns>本次加载完成的任务。</returns>
    public async Task ShowAsync()
    {
        visible = true;
        if (!historyLoaded && !preview)
        {
            historyLoaded = true;
            try
            {
                history = DirectoryHistory.Load(historyFile);
                historyWritable = true;
            }
            catch (Exception ex) { log(target, ex.Message); }
        }
        if (!preview)
        {
            await (restore ??= LoadPausedAsync());
            if (!visible || !MatchesServer)
                return;
        }
        Relocalize();
        if (Running || target.ActivePackageId == Guid.Empty || listing != null && viewedPackage == target.ActivePackageId)
            await ReadAsync(listing?.Path);
        else
        {
            viewedPackage = target.ActivePackageId;
            await ReadAsync(target.Folder, true, true);
        }
    }

    /// <summary>停止未完成的目录请求，避免旧请求覆盖新选择。</summary>
    public void Hide()
    {
        visible = false;
        read?.Cancel();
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

    /// <summary>处理地址栏和目录导航命令。</summary>
    /// <param name="action">按钮动作或侧栏中的完整路径。</param>
    /// <returns>同步界面或完成异步跳转的任务。</returns>
    public async Task BrowseAsync(string? action)
    {
        if (!visible || changing || action == null || !MatchesServer)
            return;
        switch (action)
        {
            case "back" or "forward":
                var index = directoryIndex + (action == "back" ? -1 : 1);
                if (read == null && index >= 0 && index < visitedDirectories.Count)
                    await ReadAsync(visitedDirectories[index], visitIndex: index);
                return;
            case "tree" or "stars" or "recent":
                group = action;
                RefreshShortcuts();
                return;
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
        if (!visible || changing || !MatchesServer)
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
        read?.Cancel();
        using var source = new CancellationTokenSource();
        read = source;
        if (!locating)
        {
            Message = "";
            if (!visitIndex.HasValue)
                Selected = null;
        }
        UpdateActions();
        bool failedConnection = false;
        try
        {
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
                var remote = idleBrowser ?? new RemoteFiles(target);
                idleBrowser = null;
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
                }
                catch
                {
                    failedConnection = !remote.IsConnected;
                    throw;
                }
                finally
                {
                    if (visible && read == source && remote.IsConnected && !source.IsCancellationRequested)
                        idleBrowser = remote;
                    else
                        await ReleaseAsync(remote);
                }
            }
            if (read != source || !visible || !MatchesServer)
                return;
            Message = "";
            RecordVisit(result.Path, visitIndex);
            if (locating || listing?.Path != result.Path)
                SetProperty(() => Query, "");
            listing = result;
            Address = result.Path;
            history.Recent.Remove(result.Path);
            history.Recent.Insert(0, result.Path);
            if (history.Recent.Count > 12)
                history.Recent.RemoveAt(12);
            SaveHistory();
            Filter();
            OnPropertyChanged(nameof(CurrentPath));
            OnPropertyChanged(nameof(FreeText));
            OnPropertyChanged(nameof(TargetPath));
        }
        catch (Exception ex)
        {
            if (read != source || source.IsCancellationRequested)
                return;
            if (listing != null && listing.Path == path)
            {
                listing = null;
                Filter();
                OnPropertyChanged(nameof(CurrentPath));
                OnPropertyChanged(nameof(FreeText));
            }
            Address = CurrentPath;
            Report(ex.Message);
            if (failedConnection)
                disconnected(target);
        }
        finally
        {
            if (read == source)
            {
                read = null;
                UpdateActions();
            }
        }
    }

    /// <summary>筛选时取消隐藏行的选中状态，防止误传到不可见目录。</summary>
    void Filter()
    {
        Selected = null;
        Entries = listing?.Entries.Where(item => !item.Name.StartsWith('.') &&
            item.Name.Contains(Query, StringComparison.OrdinalIgnoreCase)).ToArray() ?? [];
        OnPropertyChanged(nameof(Entries));
        OnPropertyChanged(nameof(EmptyText));
        RefreshShortcuts();
    }

    /// <summary>构建当前分支和可进入的下一级。同级目录只在右侧按需虚拟化显示。</summary>
    void RefreshShortcuts()
    {
        var rows = new List<DirectoryShortcut>();
        if (group == "tree")
        {
            var path = "/";
            var depth = 0;
            rows.Add(new(path, Translate("/  根目录", "/  Root"), PackIconKind.Harddisk, new(), CurrentPath == path));
            foreach (var name in CurrentPath.Split('/', StringSplitOptions.RemoveEmptyEntries))
            {
                path = RemotePath.Child(path, name);
                rows.Add(new(path, name, PackIconKind.FolderOpenOutline, new(Math.Min(5, ++depth) * 10, 0, 0, 0), path == CurrentPath));
            }
            foreach (var child in Entries.Where(entry => entry.IsDirectory && !entry.IsLink).Take(50))
                rows.Add(new(child.Path, child.Name, PackIconKind.FolderOutline, new(Math.Min(5, depth + 1) * 10, 0, 0, 0), false));
        }
        else
        {
            foreach (var path in group == "stars" ? history.Stars : history.Recent)
                rows.Add(new(path, path, group == "stars" ? PackIconKind.StarOutline : PackIconKind.History, new(), path == CurrentPath));
        }
        Shortcuts = rows.ToArray();
        OnPropertyChanged(nameof(Shortcuts));
        OnPropertyChanged(nameof(Group));
        OnPropertyChanged(nameof(Starred));
    }

    /// <summary>添加或取消指定目录的收藏。</summary>
    /// <param name="path">要标记的远端路径。</param>
    void ToggleStar(string path)
    {
        if (!history.Stars.Remove(path))
            history.Stars.Insert(0, path);
        SaveHistory();
        RefreshShortcuts();
    }

    /// <summary>保存少量目录偏好，写入失败时保留当前会话内的记录。</summary>
    void SaveHistory()
    {
        if (!historyWritable)
            return;
        try { history.Save(historyFile); }
        catch (Exception ex)
        {
            historyWritable = false;
            Report(ex.Message);
        }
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
        return $"{value:0.#} {units[power]}";
    }
}
