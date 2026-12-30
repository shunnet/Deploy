namespace Snet.Deploy;

/// <summary>批量运维使用独立弹窗，保持当前设备、部署包和活动页不变。</summary>
internal sealed partial class MainWindowModel
{
    IAsyncRelayCommand? maintenanceCommand;
    bool openingMaintenance;

    /// <summary>只传递项目范围，实际执行必须由用户勾选目标。</summary>
    public IAsyncRelayCommand MaintenanceCommand => maintenanceCommand ??= new AsyncRelayCommand(() => RunGuardedAsync(() => OpenMaintenanceAsync(null)));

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
    /// <param name="node">从树打开时限定本次设备范围，空值表示工具栏的当前项目范围。</param>
    /// <returns>运维窗口关闭后完成。</returns>
    async Task OpenMaintenanceAsync(ServerGroupNode? node)
    {
        if (openingMaintenance || closing || loading || saving || !preview && !Writable() ||
            node != null && !IsActiveGroupNode(node))
            return;
        openingMaintenance = true;
        IReadOnlyList<QuickCommand> commands;
        try { commands = await MaintenanceCommandsAsync(); }
        finally { openingMaintenance = false; }
        if (closing || loading || saving || readOnly || node != null && !IsActiveGroupNode(node))
            return;
        var hosts = node == null ? Visible().ToArray() : items.Where(host => InMaintenanceGroup(host, node.Location)).ToArray();
        if (node != null && hosts.Length == 0)
        {
            Log(Translate("当前项目或分组暂无服务器。", "This project or group has no servers."), "Warn");
            return;
        }
        // 打开窗口时记录对象位置。规划与预约均按引用核对，避免多台设备反复扫描整个列表。
        var positions = new Dictionary<Target, int>(items.Count, ReferenceEqualityComparer.Instance);
        for (int index = 0; index < items.Count; index++)
            positions.Add(items[index], index);
        var engine = new MaintenanceEngine(hosts, packages.ToArray(), commands, preview,
            host => saving || closing || !positions.TryGetValue(host, out var index) || index >= items.Count ||
                !ReferenceEquals(items[index], host) || node != null && !InMaintenanceGroup(host, node.Location) ||
                IsBusy(host), reservations, lifetime.Token);
        var dialog = new MaintenanceWindow(engine) { Owner = Application.Current.MainWindow };
        if (node != null)
            dialog.Title += node.Location.Path switch
            {
                "" => Translate(" · 整个项目", " · Entire project"),
                "/" => Translate(" · 仅未分组", " · Ungrouped only"),
                _ => " · " + node.Location.Path + Translate("（含下级）", " (including subgroups)")
            };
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
