namespace Snet.Deploy;

/// <summary>托盘沿用工作台的服务器、包关联、操作互斥与确认流程。</summary>
internal sealed partial class MainWindowModel
{
    /// <summary>主窗口是否隐藏，隐藏期间继续接收日志和维护连接。</summary>
    internal bool InTray { get; private set; }

    /// <summary>完整服务器目录，不受搜索、分页和树折叠影响。</summary>
    internal IReadOnlyList<Target> TrayServers => items;

    /// <summary>退出前需要用户确认的进行中任务。</summary>
    internal bool TrayBusy => active.Count != 0 || batch != null || reservations.Count != 0 || browsers.Any(pair => pair.Value.Running);

    /// <summary>退出需要等待读写操作、上传断点与目录记录保存完毕。</summary>
    internal bool LocalFilesBusy => saving || loading || importCommand?.IsRunning == true ||
        exportCommand?.IsRunning == true || saveLogCommand?.IsRunning == true ||
        browsers.Any(pair => pair.Value.Running || pair.Value.SavingFiles);

    /// <summary>隐藏时停止刷新日志控件，恢复时一次性补齐有界缓冲。</summary>
    /// <param name="hidden">主窗口是否已隐藏。</param>
    internal void SetTrayVisibility(bool hidden)
    {
        if (InTray == hidden)
            return;
        InTray = hidden;
        if (!hidden && follow)
            RefreshActivity();
    }

    /// <summary>将托盘错误保留在现有运行日志中。</summary>
    /// <param name="message">用户可读的错误描述。</param>
    internal void TrayWarning(string message) => Log(Translate("系统托盘", "System tray") + " · " + message, "Warn");

    /// <summary>仅为请求菜单诊断的进程写入有界运行日志，复用已有的过滤和导出功能。</summary>
    /// <param name="message">不含用户输入的菜单状态和相对耗时。</param>
    internal void TrayTrace(string message) => Log(Translate("托盘诊断", "Tray diagnostics") + " · " + message);

    /// <summary>确认退出会取消仍在运行的任务。</summary>
    /// <returns>仅用户明确同意时返回真。</returns>
    internal Task<bool> ConfirmExitAsync() => dialogs.ConfirmAsync(Translate("退出 Snet.Deploy", "Exit Snet.Deploy"), TrayBusy ?
        Translate("仍有任务正在运行。退出将请求取消任务、暂停传输并关闭 SSH 会话。确定退出？",
            "Tasks are running. Request cancellation, pause transfers and close SSH sessions before exiting?") :
        Translate("命令台仍已连接。退出将断开 SSH 会话，远端命令可能继续运行。确定退出？",
            "The terminal is connected. Exiting closes the SSH session. Remote commands may keep running. Exit?"));

    /// <summary>只操作菜单创建时绑定的同一个主机实例，拒绝替换过的连接配置。</summary>
    /// <param name="server">菜单中的服务器。</param>
    /// <returns>目标仍然有效且工作区可用时返回真。</returns>
    internal bool TrayTargetExists(Target server) => !closing && !loading && !saving &&
        items.Any(item => ReferenceEquals(item, server));

    /// <summary>选中目标所在页并展开祖先，不经过临时的第一行，避免额外 SSH 读取。</summary>
    /// <param name="server">目标服务器。</param>
    /// <param name="tab">要显示的页签。</param>
    /// <param name="testing">测试连接前暂缓读取远程数据。</param>
    /// <returns>是否成功定位到原服务器。</returns>
    internal bool OpenTrayServer(Target server, int tab, bool testing = false)
    {
        if (!TrayTargetExists(server))
            return false;
        if (project.Length != 0 && project != server.Project)
        {
            project = server.Project;
            OnPropertyChanged(nameof(Project));
            QueuePreferences();
        }
        if (Query.Length != 0 && !ServerGroups.Matches(server, Query))
            SetProperty(() => Query, "");
        bool changed = !ReferenceEquals(Current, server);
        if (TreeMode || !rows.Any(row => ReferenceEquals(row.Server, server)))
        {
            page = TreeMode ? 0 : Filter().TakeWhile(item => !ReferenceEquals(item, server)).Count() / 20;
            RevealGroupServer(server);
            Current = server;
            RefreshRows();
        }
        if (changed || Tab != tab)
            Select(server, tab, testing);
        return ReferenceEquals(Current, server) && SelectedRow != null;
    }

    /// <summary>取得按服务器部署顺序排列的包，保留单机覆盖的配置。</summary>
    /// <param name="server">目标主机。</param>
    /// <returns>服务器实际使用的包配置。</returns>
    internal PackageProfile[] TrayPackages(Target server)
    {
        var lookup = packages.ToDictionary(package => package.Id);
        return server.PackageIds.Where(lookup.ContainsKey).Select(id => lookup[id] with
            { Settings = lookup[id].EffectiveSettings(server) }).ToArray();
    }

    /// <summary>从托盘进入共享包编辑、选中当前服务或打开与服务器关联的 URL。</summary>
    /// <param name="id">菜单绑定的部署包编号。</param>
    /// <param name="server">关联的主机，编辑共享包时可为空。</param>
    /// <param name="action">操作名称。</param>
    /// <returns>浏览器或本地编辑命令的完成任务。</returns>
    internal async Task OpenTrayPackageAsync(Guid id, Target? server, string action)
    {
        if (closing || saving || loading || server != null && !OpenTrayServer(server, Tab))
            return;
        var row = PackageRows.FirstOrDefault(choice => choice.Package.Id == id);
        if (row == null)
            return;
        if (action == "edit")
            EditPackageCommand.Execute(row);
        else if (action == "visit" && server != null)
            await VisitPackageAsync(row);
        else if (action == "select" && server != null && row.Selected)
            ActivatePackageCommand.Execute(row);
    }

    /// <summary>确认部署范围并在执行前重复校验目标和互斥状态。</summary>
    /// <param name="server">部署主机。</param>
    /// <param name="action">任务标题。</param>
    /// <returns>使用工作台部署管线的异步任务。</returns>
    internal async Task DeployFromTrayAsync(Target server, string action)
    {
        if (!TrayTargetExists(server) || !CanDeploy(server))
            return;
        string content = server.Name + " · " + server.Host + "\n" +
            string.Join("\n", TrayPackages(server).Select(p => p.Name + " · " + p.Settings.Unit));
        if (await dialogs.ConfirmAsync(action, content) && TrayTargetExists(server) && CanDeploy(server))
            await DeployOneAsync(server);
    }

    /// <summary>按服务生成与工作台一致的管理操作，在变更前确认主机和单元名。</summary>
    /// <param name="server">原始主机实例。</param>
    /// <param name="package">应用独立覆盖后的服务包。</param>
    /// <param name="add">菜单动作构建器。</param>
    internal void AddTrayServices(Target server, PackageProfile package, Action<string, string, Func<Task>> add)
    {
        foreach (var (label, command, icon) in ServiceActions(package.Settings.UserService))
        {
            add(icon, label, async () =>
            {
                if (!TrayTargetExists(server) || server.State == "离线" || IsBusy(server))
                    return;
                if (command is not ("status" or "watch" or "follow" or "logs") &&
                    !await dialogs.ConfirmAsync(label, server.Name + " · " + server.Host + "\n" + package.Name + " · " + package.Settings.Unit))
                    return;
                if (!TrayTargetExists(server) || server.State == "离线" || IsBusy(server))
                    return;
                await OpenTrayPackageAsync(package.Id, server, "select");
                if (Current is not { } target || target.SessionId != server.SessionId || target.ActivePackageId != package.Id ||
                    target.Unit != package.Settings.Unit || target.State == "离线" || IsBusy(target))
                    return;
                await RunServiceActionAsync(target, label, command);
            });
        }
    }

    /// <summary>停止任务需明确确认，继续传输必须先定位原服务器的磁盘页。</summary>
    /// <param name="task">带操作身份的任务快照。</param>
    /// <param name="action">暂停、继续或取消。</param>
    /// <returns>运行或取消任务的异步操作。</returns>
    internal async Task ControlTrayTaskAsync(TrayTaskInfo task, string action)
    {
        if (action == "cancel" && !await dialogs.ConfirmAsync(Translate("停止任务", "Stop task"),
            task.Server.Name + " · " + task.Server.Host + "\n" + task.Name))
            return;
        if (!TrayTargetExists(task.Server) || action == "resume" && !OpenTrayServer(task.Server, 6))
            return;
        await RunTrayTaskAsync(task, action);
    }
}
