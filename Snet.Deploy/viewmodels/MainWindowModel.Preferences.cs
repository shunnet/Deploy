using System.Windows.Threading;

namespace Snet.Deploy;

/// <summary>读取工作台偏好，在界面线程合并变更并在后台串行保存。</summary>
internal sealed partial class MainWindowModel
{
    static readonly string workbenchFile = Path.Combine(Config.Root, "workbench.json");
    DispatcherTimer? preferenceTimer;
    Task<bool> savingPreferences = Task.FromResult(true);
    Task<bool> savingTray = Task.FromResult(true);
    bool preferencesChanged;
    int preferredTab = 1;

    /// <summary>工作台初始化结束后，窗口才能应用与跟踪布局，避免启动覆盖原有值。</summary>
    internal Task WorkspaceReady { get; } = Task.CompletedTask;

    /// <summary>当前托盘与通知策略。整份替换可让菜单、窗口和通知始终使用同一个快照。</summary>
    public TrayPreferences TraySettings { get; private set; } = new();

    /// <summary>可跨重启恢复的窗口尺寸与最大化状态，不记录绝对坐标。</summary>
    internal (double Width, double Height, bool Maximized) WindowLayout { get; private set; }

    /// <summary>记录正常窗口尺寸，连续拖动窗口时合并写入。</summary>
    /// <param name="width">普通状态窗口宽度。</param>
    /// <param name="height">普通状态窗口高度。</param>
    /// <param name="maximized">是否最大化。</param>
    internal void RememberLayout(double width, double height, bool maximized)
    {
        if (width <= 0 || height <= 0 || !double.IsFinite(width) || !double.IsFinite(height) ||
            WindowLayout == (width, height, maximized))
            return;
        WindowLayout = (width, height, maximized);
        QueuePreferences();
    }

    /// <summary>只恢复已经存在的项目、服务器和关联包，所有远程操作仍须通过本次 SSH 验证。</summary>
    /// <param name="workspace">已读取并校验的本机清单，尚未绑定到界面。</param>
    /// <returns>上次选择的有效服务器，无匹配时返回当前项目的第一台。</returns>
    async Task<Target?> LoadPreferencesAsync(PortableWorkspace workspace)
    {
        Target? selected = null;
        try
        {
            // 当前清单尚未发布，批量定位和重建服务可在后台完成。
            var token = lifetime.Token;
            var registration = (Application.Current as App)?.StartupRegistration;
            var (preferences, restored, startup) = await Task.Run(async () =>
            {
                var saved = await WorkbenchPreferences.LoadAsync(workbenchFile, token).ConfigureAwait(false);
                bool? startupEnabled;
                try { startupEnabled = registration?.IsEnabled() ?? false; }
                catch (Exception error) when (error is UnauthorizedAccessException or System.Security.SecurityException or IOException)
                {
                    startupEnabled = null;
                }
                return (saved, saved.RestoreSelection(workspace.Servers, workspace.Packages), startupEnabled);
            }, token);
            if (closing)
                return null;
            if (startup == null)
                Log(Translate("无法读取当前用户的 Windows 启动项。", "Could not read Windows startup settings for this user."), "Warn");
            TraySettings = preferences.TraySettings with { StartWithWindows = startup == true };
            OnPropertyChanged(nameof(TraySettings));
            selected = restored;
            ParallelLimit = preferences.ParallelLimit;
            StopAfterFailure = preferences.StopAfterFailure;
            AutoCleanBackups = preferences.AutoCleanBackups;
            BackupRetentionCount = preferences.BackupRetentionCount;
            WindowLayout = (preferences.WindowWidth, preferences.WindowHeight, preferences.Maximized);
            preferredTab = Tab = preferences.Tab;
            filterLog = preferences.FilterLog;
            OnPropertyChanged(nameof(LogFilterHint));
            OnPropertyChanged(nameof(LogFilterIcon));
            project = workspace.Servers.Any(server => server.Project == preferences.Project) ? preferences.Project : "";
        }
        catch (Exception error) when (!closing)
        {
            Log(Translate("工作台偏好加载失败，使用默认设置", "Could not load workspace preferences, using defaults") +
                " · " + error.Message, "Warn");
        }
        var visible = workspace.Servers.Where(server => project == "" || server.Project == project);
        if (selected == null || project != "" && selected.Project != project)
            selected = visible.FirstOrDefault();
        if (!TreeMode && selected != null)
            page = visible.TakeWhile(server => !ReferenceEquals(server, selected)).Count() / 20;
        return selected;
    }

    /// <summary>提交用户主动切换的托盘选项。预览仅改变内存，正式窗口关闭和备份前等待事务完成。</summary>
    /// <param name="value">用户确认的新设置。</param>
    /// <returns>偏好与本机启动项提交完成的任务，失败时保留旧值并告知调用方。</returns>
    internal async Task UpdateTraySettingsAsync(TrayPreferences value)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (!savingTray.IsCompleted || closing || !preview && (loading || readOnly || importCommand?.IsRunning == true || exportCommand?.IsRunning == true))
            throw new InvalidOperationException(Translate("暂时无法修改托盘设置，请稍后重试。", "Tray settings are unavailable. Try again later."));
        if (TraySettings == value)
            return;
        if (preview)
        {
            TraySettings = value;
            OnPropertyChanged(nameof(TraySettings));
            return;
        }
        savingTray = SaveTraySettingsAsync(value);
        if (!await savingTray)
            throw new IOException(Translate("无法保存托盘设置，请查看运行日志。", "Could not save tray settings. Check the activity log."));
    }

    /// <summary>先写入本机偏好，再按明确的开关变更调整启动项。失败时恢复原快照。</summary>
    /// <param name="value">新的托盘设置快照。</param>
    /// <returns>两项写入全部成功时返回真。</returns>
    async Task<bool> SaveTraySettingsAsync(TrayPreferences value)
    {
        var previous = TraySettings;
        TraySettings = value;
        QueuePreferences();
        bool saved = await FlushPendingPreferencesAsync();
        if (saved && value.StartWithWindows != previous.StartWithWindows)
        {
            try
            {
                var registration = (Application.Current as App)?.StartupRegistration ??
                    throw new InvalidOperationException(Translate("当前环境无法修改启动项。", "Windows startup settings are not available."));
                await Task.Run(() => registration.SetEnabled(value.StartWithWindows), lifetime.Token);
            }
            catch (Exception error)
            {
                saved = false;
                if (!closing)
                    Log(Translate("Windows 启动项更新失败", "Windows startup update failed") + " · " + error.Message, "Warn");
            }
        }
        if (!saved)
        {
            TraySettings = previous;
            QueuePreferences();
        }
        OnPropertyChanged(nameof(TraySettings));
        // 等待注册表操作期间，用户仍可改变其他工作台偏好。
        bool flushed = await FlushPendingPreferencesAsync();
        return saved && flushed;
    }

    /// <summary>将快速连续选择合并为一次写入，演示、加载和只读模式均不修改本机设置。</summary>
    void QueuePreferences()
    {
        if (preview || readOnly || loading || closing)
            return;
        preferencesChanged = true;
        if (!savingPreferences.IsCompleted)
            return;
        if (preferenceTimer == null)
        {
            preferenceTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(250) };
            preferenceTimer.Tick += (_, _) => _ = FlushPreferencesAsync();
        }
        preferenceTimer.Stop();
        preferenceTimer.Start();
    }

    /// <summary>关闭和导出时跳过延迟，同时等待已在写入的快照及之后的所有变更。</summary>
    /// <returns>最后一份偏好已成功写入或没有变更时返回真。</returns>
    internal Task<bool> FlushPreferencesAsync() => savingTray.IsCompleted ? FlushPendingPreferencesAsync() : savingTray;

    /// <summary>在工作台串行保存队列中提交当前偏好，避免托盘更新等待自身。</summary>
    /// <returns>最新工作台偏好写入成功时返回真。</returns>
    Task<bool> FlushPendingPreferencesAsync()
    {
        preferenceTimer?.Stop();
        if (preferencesChanged && savingPreferences.IsCompleted && !preview && !readOnly && !loading && !closing)
            savingPreferences = SavePreferencesAsync();
        return savingPreferences;
    }

    /// <summary>冻结当前发布策略、日志筛选和选择，不持久化搜索词、暂停状态、会话或任务。</summary>
    /// <returns>可在后台安全序列化的独立快照。</returns>
    WorkbenchPreferences SnapshotPreferences()
    {
        var preferences = new WorkbenchPreferences
        {
            TraySettings = TraySettings,
            ParallelLimit = ParallelLimit,
            StopAfterFailure = StopAfterFailure,
            AutoCleanBackups = AutoCleanBackups,
            BackupRetentionCount = BackupRetentionCount,
            WindowWidth = WindowLayout.Width,
            WindowHeight = WindowLayout.Height,
            Maximized = WindowLayout.Maximized,
            Tab = preferredTab,
            FilterLog = filterLog,
            Project = project,
            SelectedServer = Current == null ? "" : WorkbenchPreferences.ServerKey(Current)
        };
        foreach (var item in items)
            if (item.ActivePackageId != Guid.Empty && item.ActivePackageId != item.PackageIds.FirstOrDefault())
                preferences.ActivePackages[WorkbenchPreferences.ServerKey(item)] = item.ActivePackageId;
        return preferences;
    }

    /// <summary>串行提交当前和后续变更，避免旧的异步写入覆盖最新选择。</summary>
    /// <returns>最新快照是否保存成功。</returns>
    async Task<bool> SavePreferencesAsync()
    {
        bool saved = false;
        while (preferencesChanged && !closing)
        {
            preferencesChanged = false;
            try
            {
                await SnapshotPreferences().SaveAsync(workbenchFile, lifetime.Token);
                saved = true;
            }
            catch (Exception error)
            {
                saved = false;
                if (!closing)
                    Log(Translate("工作台偏好保存失败", "Could not save workspace preferences") + " · " + error.Message, "Warn", Current);
            }
        }
        return saved;
    }
}
