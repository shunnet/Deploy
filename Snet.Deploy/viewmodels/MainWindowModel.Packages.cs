namespace Snet.Deploy;

/// <summary>包目录、服务器多选关联、当前服务操作上下文。</summary>
internal sealed partial class MainWindowModel
{
    List<PackageProfile> packages = [];
    IRelayCommand? addPackageCommand;
    IRelayCommand<PackageChoice>? editPackageCommand;
    IRelayCommand<PackageChoice>? activatePackageCommand;
    IAsyncRelayCommand<PackageChoice>? removePackageCommand;

    /// <summary>仅无服务器时展示引导。</summary>
    public bool FirstRun => items.Count == 0;

    /// <summary>已有服务器时展示详情页。</summary>
    public bool HasServers => items.Count > 0;

    /// <summary>首次启动根据已完成的步骤显示下一步。</summary>
    public string Welcome => packages.Count == 0 ? Translate("先添加部署包", "Add a package first") : Translate("接下来添加服务器", "Now add a server");

    /// <summary>按当前配置进度进入对应编辑器。</summary>
    public IRelayCommand WelcomeCommand => packages.Count == 0 ? AddPackageCommand : AddCommand;

    /// <summary>右上列表所有包及与当前服务器的关联。</summary>
    public IReadOnlyList<PackageChoice> PackageRows { get; private set; } = [];

    /// <summary>部署包数量。</summary>
    public int PackageCount => packages.Count;

    /// <summary>活动包用于版本查询、日志和服务控制。</summary>
    public string ActivePackage => packages.FirstOrDefault(p => p.Settings.Service == Current?.Service && Current.PackageIds.Contains(p.Id))?.Name ?? "";

    /// <summary>新增共享包。</summary>
    public IRelayCommand AddPackageCommand => addPackageCommand ??= new RelayCommand(() => EditPackage(null));

    /// <summary>编辑共享包，保存时检查所有绑定主机。</summary>
    public IRelayCommand<PackageChoice> EditPackageCommand => editPackageCommand ??= new RelayCommand<PackageChoice>(row => EditPackage(row?.Package));

    /// <summary>切换当前主机的服务操作目标，不改变绑定集合。</summary>
    public IRelayCommand<PackageChoice> ActivatePackageCommand => activatePackageCommand ??= new RelayCommand<PackageChoice>(row =>
    {
        if (row == null || Current == null || !row.Selected || active.ContainsKey(Current) || batch != null)
            return;
        int index = items.FindIndex(item => ReferenceEquals(item, Current));
        if (index < 0)
            return;
        var server = row.Package.Bind(Current);
        server.PackageIds = Current.PackageIds;
        server.Report = "尚未检查";
        server.DotnetPath = "";
        items[index] = server;
        Current = server;
        RefreshRows();
        Select(server);
    });

    /// <summary>仅删除未使用的包，保留远程文件和服务。</summary>
    public IAsyncRelayCommand<PackageChoice> RemovePackageCommand => removePackageCommand ??= new AsyncRelayCommand<PackageChoice>(row => RunGuardedAsync(async () =>
    {
        if (row == null || !Writable())
            return;
        if (items.Any(t => t.PackageIds.Contains(row.Package.Id)))
        {
            Log(Translate("请先在服务器中解除此包的关联", "Unlink this package from servers first"), "Warn");
            return;
        }
        if (await dialogs.ConfirmAsync(Translate("移除本地部署包", "Remove local package"), row.Package.Name))
            CommitPackages(packages.Where(p => p.Id != row.Package.Id).ToList());
    }));

    /// <summary>只在包目录变更时后台读取版本，切换服务器不重复打开项目或 ZIP。</summary>
    async Task ReadVersionsAsync(IReadOnlyList<PackageChoice> rows)
    {
        foreach (var row in rows.Where(row => row.Package.Settings.ReleaseVersion == ""))
        {
            if (closing || !ReferenceEquals(rows, PackageRows))
                return;
            try
            {
                var version = await Task.Run(() => SourceInfo.VersionHint(row.Package.Settings), lifetime.Token);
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
        OnPropertyChanged(nameof(PackageRows));
        OnPropertyChanged(nameof(ActivePackage));
        OnPropertyChanged(nameof(PackageCount));
        OnPropertyChanged(nameof(Welcome));
        OnPropertyChanged(nameof(WelcomeCommand));
    }

    /// <summary>新建或编辑部署包。</summary>
    PackageProfile? EditPackage(PackageProfile? original)
    {
        if (readOnly)
            return null;
        PackageProfile? saved = null;
        dialogs.EditPackage(new PackageEditorViewModel(original, profile =>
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
                Config.Save(items, next);
                packages = next;
                SyncPackages();
            }
            else
            {
                next[next.FindIndex(p => p.Id == profile.Id)] = profile;
                CommitPackages(next);
            }
            saved = profile;
        }));
        return saved;
    }

    /// <summary>校验完成后一次替换本地目录和服务器，避免部分写入。</summary>
    void CommitPackages(List<PackageProfile> next)
    {
        if (active.Count != 0 || batch != null)
            throw new InvalidOperationException(Translate("请等待当前任务结束后修改包", "Wait for running tasks before changing packages"));
        int index = items.FindIndex(item => ReferenceEquals(item, Current));
        var updated = PackageCatalog.Materialize(items, next);
        Config.Save(updated, next);
        packages = next;
        items.Clear();
        items.AddRange(updated);
        Current = index < 0 ? null : items[index];
        Refresh();
    }
}
