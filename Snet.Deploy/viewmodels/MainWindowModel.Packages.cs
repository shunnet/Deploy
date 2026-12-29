namespace Snet.Deploy;

/// <summary>包目录、服务器多选关联、当前服务操作上下文。</summary>
internal sealed partial class MainWindowModel
{
    List<PackageProfile> packages = [];
    IRelayCommand? addPackageCommand;
    IRelayCommand<PackageChoice>? editPackageCommand;
    IRelayCommand<PackageChoice>? activatePackageCommand;
    IAsyncRelayCommand<PackageChoice>? visitPackageCommand;
    IAsyncRelayCommand<PackageChoice>? removePackageCommand;

    /// <summary>仅无服务器时展示引导。</summary>
    public bool FirstRun => items.Count == 0;

    /// <summary>已有服务器时展示详情页。</summary>
    public bool HasServers => items.Count > 0;

    /// <summary>首次启动根据已完成的步骤显示下一步。</summary>
    public string Welcome => loading ? Translate("正在读取配置…", "Loading settings…")
        : readOnly ? Translate("读取失败，请检查配置文件", "Could not load settings. Check the configuration file.")
        : packages.Count == 0 ? Translate("先添加部署包", "Add a package first") : Translate("接下来添加服务器", "Now add a server");

    /// <summary>按当前配置进度进入对应编辑器。</summary>
    public IRelayCommand WelcomeCommand => packages.Count == 0 ? AddPackageCommand : AddCommand;

    /// <summary>右上列表所有包及与当前服务器的关联。</summary>
    public IReadOnlyList<PackageChoice> PackageRows { get; private set; } = [];

    /// <summary>当前服务器上用于服务控制的包，与列表操作选中的行相互独立。</summary>
    public PackageChoice? ActiveChoice => PackageRows.FirstOrDefault(row => row.IsActive);

    PackageChoice? selectedPackageRow;
    Guid? packageSelectionSession;

    /// <summary>工作台列表的单行选择。键盘切换沿用包名点击逻辑，行按钮只更新选择。</summary>
    public PackageChoice? SelectedPackageRow
    {
        get => selectedPackageRow;
        set
        {
            if (value != null && !ReferenceEquals(value, selectedPackageRow))
                ActivatePackageCommand.Execute(value);
        }
    }

    /// <summary>先选中有效行，不改变服务目标、服务器勾选或磁盘浏览位置。</summary>
    /// <param name="row">本次按钮所绑定的部署包行。</param>
    /// <returns>行仍属于当前目录且工作台可以继续处理命令时返回真。</returns>
    bool SelectPackageRow(PackageChoice row)
    {
        if (closing || !PackageRows.Contains(row))
            return false;
        if (!ReferenceEquals(selectedPackageRow, row))
        {
            selectedPackageRow = row;
            OnPropertyChanged(nameof(SelectedPackageRow));
        }
        return true;
    }

    /// <summary>部署包数量。</summary>
    public int PackageCount => packages.Count;

    /// <summary>活动包用于版本查询、日志和服务控制。</summary>
    public string ActivePackage => packages.FirstOrDefault(p => p.Id == Current?.ActivePackageId)?.Name ?? "";

    /// <summary>新增共享包。</summary>
    public IRelayCommand AddPackageCommand => addPackageCommand ??= new RelayCommand(() => EditPackage(null));

    /// <summary>编辑共享包，保存时检查所有绑定主机。</summary>
    public IRelayCommand<PackageChoice> EditPackageCommand => editPackageCommand ??= new RelayCommand<PackageChoice>(row =>
    {
        if (row != null && SelectPackageRow(row))
            EditPackage(row.Package);
    });

    /// <summary>打开所在行部署包的地址，不改变当前服务或触发 SSH 操作。</summary>
    public IAsyncRelayCommand<PackageChoice> VisitPackageCommand => visitPackageCommand ??=
        new AsyncRelayCommand<PackageChoice>(VisitPackageAsync, row => Current is { State: not "离线" } && row?.VisitAddress != null);

    /// <summary>点击时重新确认主机和包的关联，离线演示仅记录目标地址。</summary>
    /// <param name="row">用户点击的部署包行，可以不是当前活动包。</param>
    /// <returns>将网页地址交给默认浏览器的任务。</returns>
    async Task VisitPackageAsync(PackageChoice? row)
    {
        var server = Current;
        if (server == null || server.State == "离线" || row == null || !server.PackageIds.Contains(row.Package.Id) ||
            row.Package.GetVisitAddress(server.Host) is not { } address || !SelectPackageRow(row))
            return;
        if (preview)
        {
            Log(Translate("离线预览", "Offline preview") + " · " + address.AbsoluteUri, target: server);
            return;
        }
        try
        {
            await dialogs.OpenBrowserAsync(address);
        }
        catch (Exception ex)
        {
            Log(Translate("无法打开默认浏览器", "Could not open the default browser") + " · " + address.AbsoluteUri + " · " + ex.Message, "Error", server);
        }
    }

    /// <summary>切换当前主机的服务操作目标，不改变绑定集合。</summary>
    public IRelayCommand<PackageChoice> ActivatePackageCommand => activatePackageCommand ??= new RelayCommand<PackageChoice>(row =>
    {
        if (row == null || !SelectPackageRow(row) || Current == null)
            return;
        if (row.Package.Id == Current.ActivePackageId || !row.Selected && FilesVisible)
        {
            LocatePackage(row.Package);
            return;
        }
        if (!row.Selected)
        {
            Log(Translate("该包未关联，请在服务器编辑窗口中勾选。", "Select this package in the server editor to link it."), target: Current);
            return;
        }
        if (saving || IsBusy(Current))
        {
            Log(Translate("当前主机忙，请在任务完成后切换服务", "Wait for the current task to finish before switching services."), "Warn");
            return;
        }
        int index = items.FindIndex(item => ReferenceEquals(item, Current));
        if (index < 0)
            return;
        var server = row.Package.Bind(Current);
        RebindFiles(Current, server);
        items[index] = server;
        SyncConnections();
        Current = server;
        RefreshRows(forceSelection: true);
        LocatePackage(row.Package);
    });

    /// <summary>仅删除未使用的包，保留远程文件和服务。</summary>
    public IAsyncRelayCommand<PackageChoice> RemovePackageCommand => removePackageCommand ??= new AsyncRelayCommand<PackageChoice>(row => RunGuardedAsync(async () =>
    {
        if (row == null || !SelectPackageRow(row) || !Writable())
            return;
        if (items.Any(t => t.PackageIds.Contains(row.Package.Id)))
        {
            Log(Translate("请先在服务器中解除此包的关联", "Unlink this package from servers first"), "Warn");
            return;
        }
        if (await dialogs.ConfirmAsync(Translate("移除本地部署包", "Remove local package"), row.Package.Name) &&
            !closing && PackageRows.Contains(row) && !items.Any(t => t.PackageIds.Contains(row.Package.Id)))
            await CommitPackagesAsync(packages.Where(p => p.Id != row.Package.Id).ToList());
    }));

    /// <summary>只在包目录变更时后台读取版本，切换服务器不重复打开项目或 ZIP。</summary>
    /// <param name="rows">当前包目录的列表快照。</param>
    /// <returns>版本提示读取任务。</returns>
    async Task ReadVersionsAsync(IReadOnlyList<PackageChoice> rows)
    {
        foreach (var row in rows.Where(row => row.Package.Settings.ReleaseVersion == ""))
        {
            if (closing || !ReferenceEquals(rows, PackageRows))
                return;
            try
            {
                var version = await Task.Run(() => SourceInfo.VersionHint(row.Package.Settings), lifetime.Token);
                if (closing || !ReferenceEquals(rows, PackageRows))
                    return;
                if (version != "")
                    row.Version = version;
            }
            catch (OperationCanceledException) { return; }
            catch (Exception) { /* 不可读的来源保持自动，预检时提供具体原因。 */ }
        }
    }

    /// <summary>选择服务器后同步所有勾选标记。</summary>
    void SyncPackages()
    {
        // 保存编辑会重建行实例。只在同一服务器按包标识恢复选择，换服或已删除时跟随当前服务。
        var selectedId = packageSelectionSession == Current?.SessionId ? selectedPackageRow?.Package.Id : null;
        packageSelectionSession = Current?.SessionId;
        var linked = Current?.PackageIds.ToHashSet() ?? [];
        if (!PackageRows.Select(row => row.Package).SequenceEqual(packages, ReferenceEqualityComparer.Instance))
        {
            PackageRows = packages.Select(p => new PackageChoice(p, linked.Contains(p.Id))).ToArray();
            if (!preview)
                _ = ReadVersionsAsync(PackageRows);
        }
        else
            foreach (var row in PackageRows)
                row.Selected = linked.Contains(row.Package.Id);
        foreach (var row in PackageRows)
        {
            row.IsActive = row.Package.Id == Current?.ActivePackageId;
            row.RefreshVisitAddress(Current?.Host);
        }
        selectedPackageRow = PackageRows.FirstOrDefault(row => row.Package.Id == selectedId) ?? ActiveChoice;
        visitPackageCommand?.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(PackageRows));
        OnPropertyChanged(nameof(SelectedPackageRow));
        OnPropertyChanged(nameof(ActiveChoice));
        OnPropertyChanged(nameof(ActivePackage));
        OnPropertyChanged(nameof(PackageCount));
        OnPropertyChanged(nameof(Welcome));
        OnPropertyChanged(nameof(WelcomeCommand));
    }

    /// <summary>新建或编辑部署包。</summary>
    /// <param name="original">待修改的包，新增时为空。</param>
    /// <returns>已保存的部署包，取消时为空。</returns>
    PackageProfile? EditPackage(PackageProfile? original)
    {
        if (readOnly || saving)
            return null;
        PackageProfile? saved = null;
        dialogs.EditPackage(new PackageEditorViewModel(original, async profile =>
        {
            if (!Writable())
                throw new InvalidOperationException(Translate("演示模式不保存", "Preview is read-only"));
            if (packages.Any(p => p.Id != profile.Id && p.Name.Equals(profile.Name, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException(Translate("部署包名称已存在", "Duplicate package name"));
            var next = packages.ToList();
            if (original == null)
            {
                // 新增未绑定的包不替换服务器对象，保留打开的编辑副本和正在运行的任务。
                next.Add(profile);
                await SaveAsync(items, next);
                packages = next;
                SyncPackages();
            }
            else
            {
                next[next.FindIndex(p => p.Id == profile.Id)] = profile;
                await CommitPackagesAsync(next);
            }
            saved = profile;
        }));
        return saved;
    }

    /// <summary>校验完成后一次替换本地目录和服务器，避免部分写入。</summary>
    /// <param name="next">修改后的部署包清单。</param>
    /// <returns>工作区持久化与绑定刷新任务。</returns>
    async Task CommitPackagesAsync(List<PackageProfile> next)
    {
        if (active.Count != 0 || batch != null || reservations.Count != 0)
            throw new InvalidOperationException(Translate("请等待当前任务结束后修改包", "Wait for running tasks before changing packages"));
        var updated = RebindPackages(items, packages, next);
        // 所有服务器的服务名、路径和端口冲突由保存流程在后台统一校验。
        await SaveAsync(updated, next, validate: true);
        int index = items.FindIndex(item => ReferenceEquals(item, Current));
        for (int i = 0; i < items.Count; i++)
            if (!ReferenceEquals(items[i], updated[i]))
            {
                // 写盘期间心跳可能已失效，不能用保存前的在线副本覆盖断线状态。
                if (items[i].State == "离线")
                    ClearConnection(updated[i]);
                RebindFiles(items[i], updated[i]);
            }
        packages = next;
        items.Clear();
        items.AddRange(updated);
        Current = index < 0 ? null : items[index];
        Refresh();
    }

    /// <summary>仅重建受修改包影响的服务上下文，保留主机身份和已有选择。完整冲突检查在保存前执行。</summary>
    /// <param name="servers">当前工作区目标。</param>
    /// <param name="previous">保存前的包清单。</param>
    /// <param name="next">待写入的包清单。</param>
    /// <returns>顺序不变的新目标集合。</returns>
    internal static List<Target> RebindPackages(List<Target> servers, List<PackageProfile> previous, List<PackageProfile> next)
    {
        var updated = servers.ToList();
        var old = previous.ToDictionary(p => p.Id);
        var catalog = next.ToDictionary(p => p.Id);
        for (var i = 0; i < servers.Count; i++)
        {
            var original = servers[i];
            if (original.PackageIds.All(id => ReferenceEquals(old.GetValueOrDefault(id), catalog.GetValueOrDefault(id))))
                continue;
            var profiles = PackageCatalog.ResolveIndexed(original, catalog);
            var selected = profiles.FirstOrDefault(profile => profile.Id == original.ActivePackageId) ?? profiles[0];
            updated[i] = selected.Bind(original);
            updated[i].Report = "尚未检查";
        }
        return updated;
    }
}
