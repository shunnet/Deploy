namespace Snet.Deploy;

/// <summary>批量运维使用独立弹窗，保持当前设备、部署包和活动页不变。</summary>
internal sealed partial class MainWindowModel
{
    IAsyncRelayCommand? maintenanceCommand;

    /// <summary>只传递项目范围，实际执行必须由用户勾选目标。</summary>
    public IAsyncRelayCommand MaintenanceCommand => maintenanceCommand ??= new AsyncRelayCommand(() => RunGuardedAsync(OpenMaintenanceAsync));

    /// <summary>命令库损坏时只停用批量快捷命令，其他运维任务仍可用，原始文件保持不变。</summary>
    /// <returns>可用于建立执行清单的命令快照。</returns>
    async Task<IReadOnlyList<QuickCommand>> MaintenanceCommandsAsync()
    {
        if (quickCommands is { Ready: true } panel)
            return panel.Snapshot;
        if (preview)
            return QuickCommandStore.Defaults().Commands;
        try { return (await Task.Run(QuickCommandStore.Load, lifetime.Token)).Commands; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException)
        {
            Log(Translate("无法读取 config/commands.json，本次批量运维已停用快捷命令。",
                "Cannot read config/commands.json. Quick commands are unavailable for this batch."), "Warn");
            return [];
        }
    }

    /// <summary>读取命令库快照并复用工作台预约，禁止在预览模式读取真实配置。</summary>
    /// <returns>运维窗口关闭后完成。</returns>
    async Task OpenMaintenanceAsync()
    {
        if (closing || !preview && !Writable())
            return;
        var commands = await MaintenanceCommandsAsync();
        if (closing)
            return;
        // 打开窗口时记录对象位置。规划与预约均按引用核对，避免多台设备反复扫描整个列表。
        var positions = new Dictionary<Target, int>(items.Count, ReferenceEqualityComparer.Instance);
        for (int index = 0; index < items.Count; index++)
            positions.Add(items[index], index);
        var engine = new MaintenanceEngine(Visible().ToArray(), packages.ToArray(), commands, preview,
            host => saving || closing || !positions.TryGetValue(host, out var index) || index >= items.Count ||
                !ReferenceEquals(items[index], host) || IsBusy(host), reservations, lifetime.Token);
        var dialog = new MaintenanceWindow(engine) { Owner = Application.Current.MainWindow };
        try { dialog.ShowDialog(); }
        finally
        {
            foreach (var row in Rows)
                row.Update();
            ResumePreflight();
            NotifyDetails();
        }
    }
}
