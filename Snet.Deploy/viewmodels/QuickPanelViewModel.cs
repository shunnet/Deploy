namespace Snet.Deploy;

/// <summary>工作台共享的快捷命令目录，面板关闭后不保持终端引用。磁盘读写在后台串行执行。</summary>
internal sealed class QuickPanelViewModel : BindNotify
{
    private readonly MainWindowModel owner;
    private readonly IDesktopDialogs dialogs;
    private readonly bool preview;
    private readonly CancellationToken token;
    private QuickCommandStore store = QuickCommandStore.Defaults();
    private Task? initialization;
    private Task<bool> saves = Task.FromResult(true);
    private bool readOnly;
    private bool resolving;
    private long revision;
    private UiCancellation? remoteRead;

    /// <summary>只初始化内存目录，首次进入命令台时按需加载文件。</summary>
    /// <param name="owner">提供当前服务器、部署包和终端的工作台。</param>
    /// <param name="dialogs">使用工作台的 Snet 对话框。</param>
    /// <param name="preview">仅在内存中演示，不使用本地配置。</param>
    /// <param name="token">工作台生命周期。</param>
    internal QuickPanelViewModel(MainWindowModel owner, IDesktopDialogs dialogs, bool preview, CancellationToken token)
    {
        this.owner = owner;
        this.dialogs = dialogs;
        this.preview = preview;
        this.token = token;
        ActionCommand = new AsyncRelayCommand<string>(ActAsync);
        Refresh();
    }

    /// <summary>视图注入的模态编辑器和导入审阅器。</summary>
    internal Func<QuickEditorViewModel, bool>? ShowDialog { get; set; }

    /// <summary>JSON 文件选择器，导出时参数为真。</summary>
    internal Func<bool, string?>? ChooseJson { get; set; }

    /// <summary>菜单打开时锁定的目录项，与终端主机无关。</summary>
    internal QuickCommand? Selected { get; set; }

    /// <summary>关闭工作台前需等待已提交的配置写入。</summary>
    internal bool Saving => !saves.IsCompleted;

    /// <summary>等待最新快照写完，等待过程中有新的修改时一并等待。</summary>
    /// <returns>没有待保存的更改或最新快照保存成功时为真，保存失败或已取消时为假。</returns>
    internal async Task<bool> FlushAsync()
    {
        while (true)
        {
            var pending = saves;
            bool success = await pending;
            if (ReferenceEquals(pending, saves))
                return success;
        }
    }

    /// <summary>可共享给批量运维的当前内存目录。</summary>
    internal IReadOnlyList<QuickCommand> Snapshot => store.Commands;

    /// <summary>已从本地或演示配置装入完整命令库。</summary>
    internal bool Ready => initialization?.IsCompletedSuccessfully == true && !readOnly && !token.IsCancellationRequested;

    /// <summary>统一处理目录和条目动作。</summary>
    public IAsyncRelayCommand<string> ActionCommand { get; }

    /// <summary>固定后保留面板和宽度。</summary>
    public bool Pinned => store.Pinned;

    /// <summary>上一次用户调整的宽度。</summary>
    public double Width => store.Width;

    /// <summary>当前侧栏是否打开。</summary>
    public bool IsOpen
    {
        get => GetProperty(() => IsOpen);
        internal set => SetProperty(() => IsOpen, value);
    }

    /// <summary>当前操作提示，不回显密码或脚本内容。</summary>
    public string Notice => notice?.Invoke() ?? "";

    Func<string>? notice;

    /// <summary>仅延迟计算提示文案，不重新执行关联的命令或文件操作。</summary>
    /// <param name="text">提示的取词函数，空值表示清除提示。</param>
    void SetNotice(Func<string>? text)
    {
        notice = text;
        OnPropertyChanged(nameof(Notice));
    }

    /// <summary>保留原始诊断文本，不持有异常对象。</summary>
    /// <param name="message">本次操作的诊断信息。</param>
    void ShowError(string message) => SetNotice(() => message);

    /// <summary>命令搜索词，同步检索名称、分组、说明和脚本。</summary>
    public string Query
    {
        get => GetProperty(() => Query) ?? "";
        set { if (SetProperty(() => Query, value ?? "")) Refresh(); }
    }

    /// <summary>包含分组标题的虚拟化列表。</summary>
    public IReadOnlyList<QuickItem> Rows
    {
        get => GetProperty(() => Rows) ?? [];
        private set => SetProperty(() => Rows, value);
    }

    /// <summary>当前筛选标签。</summary>
    public string Filter => store.Filter;

    /// <summary>窗口初始化或语言切换时同步目录，不在离线演示中写磁盘。</summary>
    /// <returns>命令库已可使用的任务。</returns>
    internal Task InitializeAsync() => initialization ??= LoadAsync();

    /// <summary>异步加载失败时禁用保存，防止用默认值覆盖坏文件。</summary>
    /// <returns>首次装入任务。</returns>
    private async Task LoadAsync()
    {
        try
        {
            store = preview ? QuickCommandStore.Defaults() : await Task.Run(QuickCommandStore.Load, token);
            if (token.IsCancellationRequested) return;
            if (Pinned) IsOpen = true;
            Refresh();
            OnPropertyChanged(nameof(Width));
            OnPropertyChanged(nameof(Pinned));
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch
        {
            readOnly = true;
            SetNotice(static () => App.Translate("CouldNotReadCommandsJsonLibrary"));
        }
    }

    /// <summary>语言切换只更新内置命令名称，不更改用户输入或终端内容。</summary>
    internal void Relocalize()
    {
        store = store.Relocalize();
        OnPropertyChanged(nameof(Notice));
        Refresh();
    }

    /// <summary>单次遍历生成列表；最近使用仅保存编号。</summary>
    private void Refresh()
    {
        string term = Query.Trim();
        IEnumerable<QuickCommand> source = store.Commands;
        if (Filter == "favorites") source = source.Where(item => item.Favorite);
        if (Filter == "recent")
        {
            var map = source.ToDictionary(item => item.Id);
            source = store.Recent.Where(map.ContainsKey).Select(id => map[id]);
        }
        bool Matches(string text) => text.Contains(term, StringComparison.OrdinalIgnoreCase);
        if (term.Length != 0)
            source = source.Where(item => Matches(item.Group) || Matches(item.Name) || Matches(item.Description) || Matches(item.Command));
        List<QuickItem> rows = [];
        if (Filter == "recent") rows.AddRange(source.Select(item => new QuickItem(item.Group, item)));
        else
        {
            var collapsed = term.Length == 0 && store.Collapsed.Count != 0 ? store.Collapsed.ToHashSet() : null;
            foreach (var group in source.GroupBy(item => item.Group))
            {
                bool folded = collapsed?.Contains(group.Key) == true;
                rows.Add(new(group.Key, null, group.Count(), folded));
                if (!folded) rows.AddRange(group.Select(item => new QuickItem(group.Key, item)));
            }
        }
        Rows = rows;
        OnPropertyChanged(nameof(Filter));
    }

    /// <summary>更新筛选或折叠偏好。损坏的命令库仅在本次窗口内变更显示方式。</summary>
    /// <param name="next">只修改视图属性的快照。</param>
    private void ChangeView(QuickCommandStore next)
    {
        if (readOnly)
        {
            store = next;
            Refresh();
        }
        else
            Commit(next);
    }

    /// <summary>提交一个完整快照，后台写入顺序与界面操作一致。</summary>
    /// <param name="next">新的目录快照。</param>
    /// <param name="redraw">是否重新生成可见行。</param>
    private void Commit(QuickCommandStore next, bool redraw = true)
    {
        if (!Ready) return;
        if (!ReferenceEquals(next.Commands, store.Commands))
        {
            next.Validate();
            if (next.Collapsed.Count != 0)
                next = next with { Collapsed = next.Collapsed.Intersect(next.Commands.Select(item => item.Group)).ToArray() };
        }
        store = next;
        if (!preview) saves = SaveAsync(saves, next, ++revision);
        if (redraw) Refresh();
    }

    /// <summary>先完成上一次写入，再写入当前快照，避免快速操作互相覆盖。</summary>
    /// <param name="previous">之前的保存任务。</param>
    /// <param name="next">待提交到磁盘的目录。</param>
    /// <param name="number">跳过排队期间已被后续完整快照替代的过期写入。</param>
    /// <returns>保存成功或由后续快照接管时为真，失败或取消时为假。</returns>
    private async Task<bool> SaveAsync(Task previous, QuickCommandStore next, long number)
    {
        try
        {
            await previous;
            if (number == revision)
                await next.SaveAsync(token);
            return true;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch
        {
            if (number == revision)
                SetNotice(static () => App.Translate("SaveFailedCheckConfigDirectoryPermissions"));
        }
        return false;
    }

    /// <summary>收起面板、离开命令台或切换目标时，停止未完成的版本取值。</summary>
    internal void CancelRead()
    {
        if (remoteRead == null) return;
        UiCancellation.Request(remoteRead);
        SetNotice(null);
    }

    /// <summary>仅在用户结束拖动后持久化尺寸。</summary>
    /// <param name="width">侧栏设备无关宽度。</param>
    internal void Resize(double width)
    {
        if (double.IsFinite(width) && Math.Abs(store.Width - width) >= 1)
            Commit(store with { Width = Math.Clamp(Math.Round(width), 220, 360) }, false);
    }

    /// <summary>在同组内拖动排序，也可以把自定义命令移入目标组。</summary>
    /// <param name="source">被拖动的条目。</param>
    /// <param name="destination">放置位置或分组标题。</param>
    internal void Move(QuickCommand source, QuickItem destination)
    {
        if (source == destination.Command || Filter != "all" || Query.Length != 0 || !store.Commands.Contains(source) ||
            !store.Commands.Any(c => c.Group == destination.Group))
            return;
        if (source.IsBuiltIn && source.Group != destination.Group)
        {
            SetNotice(static () => App.Translate("DuplicateBuiltCommandBeforeMovingDifferent"));
            return;
        }
        var list = store.Commands.ToList();
        int index = destination.Command == null ? list.FindIndex(c => c.Group == destination.Group) : list.IndexOf(destination.Command);
        if (index < 0) return;
        list.Remove(source);
        list.Insert(Math.Min(index, list.Count), source with { Group = destination.Group });
        Commit(store with { Commands = list.ToArray(), Collapsed = store.Collapsed.Except([destination.Group]).ToArray() });
    }

    /// <summary>处理增删改、导入导出、恢复与筛选，导入内容不自动执行。</summary>
    /// <param name="action">按钮或菜单携带的操作名。</param>
    /// <returns>本次编辑或文件操作。</returns>
    private async Task ActAsync(string? action)
    {
        await InitializeAsync();
        if (token.IsCancellationRequested) return;
        if (action is "all" or "favorites" or "recent")
        {
            if (Filter != action)
                ChangeView(store with { Filter = action });
            else
                Refresh();
            return;
        }
        if (readOnly && action != "export") return;
        SetNotice(null);
        var selected = Selected;
        try
        {
            switch (action)
            {
                case "pin":
                    Commit(store with { Pinned = !Pinned }, false);
                    OnPropertyChanged(nameof(Pinned));
                    break;
                case "new":
                case "edit":
                case "copy":
                case "move":
                    if (action != "new" && selected == null) break;
                    var source = action == "new" ? new QuickCommand { Group = selected?.Group ?? App.Translate("自定义") } : selected!;
                    bool duplicate = action == "copy" || source.IsBuiltIn;
                    if (duplicate)
                        source = source with { Id = Guid.NewGuid(), Name = App.Format("CopyNameFormat", source.Name), RequiresConfirmation = true, AllowBatch = false };
                    var editor = new QuickEditorViewModel(source, store.Commands, owner.Current, owner.ActivePackage);
                    if (ShowDialog?.Invoke(editor) != true || editor.Result is not { } item) break;
                    bool replace = !duplicate && action != "new";
                    Query = "";
                    Commit(store with
                    {
                        Filter = "all",
                        Collapsed = store.Collapsed.Except([item.Group]).ToArray(),
                        Commands = replace ? store.Commands.Select(c => c.Id == item.Id ? item : c).ToArray() : [.. store.Commands, item]
                    });
                    break;
                case "favorite" when selected != null:
                    Commit(store with { Commands = store.Commands.Select(c => c.Id == selected.Id ? c with { Favorite = !c.Favorite } : c).ToArray() });
                    break;
                case "delete" when selected != null:
                    if (await dialogs.ConfirmAsync(App.Translate("移除快捷命令"), selected.ToString()))
                        Commit(store with { Commands = store.Commands.Where(c => c.Id != selected.Id).ToArray(), Recent = store.Recent.Except([selected.Id]).ToArray() });
                    break;
                case "restore":
                    if (await dialogs.ConfirmAsync(App.Translate("恢复内置命令"), App.Translate("KeepCustomCommandsRestoreBuiltIns")))
                        Commit(store.Restore());
                    break;
                case "export":
                    if (ChooseJson?.Invoke(true) is { } destination)
                    {
                        await store.ExportAsync(destination, token);
                        SetNotice(static () => App.Translate("CommandLibraryExported"));
                    }
                    break;
                case "import":
                    if (ChooseJson?.Invoke(false) is { } path)
                    {
                        var incoming = await Task.Run(() => QuickCommandStore.Import(path), token);
                        if (token.IsCancellationRequested || incoming.Length == 0) break;
                        var review = new QuickEditorViewModel(incoming);
                        if (ShowDialog?.Invoke(review) == true)
                        {
                            int previous = store.Commands.Count;
                            Commit(store.Merge(incoming));
                            int added = store.Commands.Count - previous;
                            SetNotice(() => App.Format("ImportedDuplicatesSkippedFormat", added));
                        }
                    }
                    break;
            }
        }
        catch (InvalidDataException ex) { ShowError(ex.Message); }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch { SetNotice(static () => App.Translate("OperationFailedCheckFileFormatFolder")); }
    }

    /// <summary>折叠分组、单击填入或双击执行。版本读取结束时重新检查同一主机、包与终端。</summary>
    /// <param name="row">点击的行。</param>
    /// <param name="run">双击或显式选择执行。</param>
    /// <returns>命令是否已经成功填入。</returns>
    internal async Task<bool> UseAsync(QuickItem row, bool run)
    {
        if (resolving || token.IsCancellationRequested || initialization?.IsCompletedSuccessfully != true) return false;
        if (row.Command is not { } command)
        {
            if (!run && Query.Length == 0 && Rows.Contains(row))
            {
                var collapsed = store.Collapsed.ToHashSet();
                if (!collapsed.Add(row.Group)) collapsed.Remove(row.Group);
                ChangeView(store with { Collapsed = collapsed.ToArray() });
            }
            return false;
        }
        if (!store.Commands.Contains(command)) return false;
        if (owner.Terminal is not { CanEnterCommand: true } terminal)
        {
            SetNotice(static () => App.Translate("ConnectSSHWaitPrompt"));
            return false;
        }
        resolving = true;
        try
        {
            var target = terminal.Server;
            int generation = terminal.Generation;
            string package = owner.ActivePackage;
            string version = "";
            if (command.RequiresVersion)
            {
                SetNotice(static () => App.Translate("ReadingCurrentRelease"));
                if (preview) version = target.ReleaseVersion;
                else
                {
                    target.RequireVerifiedConnection();
                    target.Validate();
                    await using var request = new UiCancellation(token);
                    remoteRead = request;
                    string result;
                    try
                    {
                        await using var remote = new Remote(target);
                        result = await remote.RunAsync(Remote.Script("versions", $"base='{target.Folder}'\n"), request.Token, 10);
                        if (request.IsCancellationRequested) return false;
                    }
                    catch (Exception) when (request.IsCancellationRequested) { return false; }
                    finally { remoteRead = null; }
                    version = ReleaseRecord.Parse(result)[0].Version;
                }
            }
            if (token.IsCancellationRequested || owner.Terminal != terminal || terminal.Generation != generation ||
                !ReferenceEquals(terminal.Server, target) || store.ResolvePending(command) is not { } current)
            {
                if (command.RequiresVersion) SetNotice(null);
                return false;
            }
            command = current;
            string line = QuickTemplate.TerminalLine(command, target, package, version);
            if (!terminal.StageQuickCommand(command, line))
            {
                SetNotice(static () => App.Translate("FinishCurrentInputOrInstallerPrompt"));
                return false;
            }
            bool execute = run && command.IsTrustedReadOnly;
            SetNotice(execute ? null : static () => App.Translate("ReviewCommandPressEnter"));
            if (execute) await terminal.SendCommand.ExecuteAsync(null);
            if (!token.IsCancellationRequested && store.Recent.FirstOrDefault() != command.Id)
                // 当前列表保持稳定。双击过程中重排序可能使第二次按下落到另一条命令。
                Commit(store with { Recent = new[] { command.Id }.Concat(store.Recent).Distinct().Take(12).ToArray() }, false);
            return true;
        }
        catch (InvalidDataException ex) { ShowError(ex.Message); }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch { SetNotice(static () => App.Translate("CouldNotPrepareCommandCheckConnection")); }
        finally { resolving = false; }
        return false;
    }
}
