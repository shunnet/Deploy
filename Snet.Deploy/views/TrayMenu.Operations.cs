using System.Windows.Controls;
using System.Windows.Media;
using Snet.Windows.Controls.property.wpf;
using Symbol = Wpf.Ui.Controls.SymbolRegular;

namespace Snet.Deploy;

/// <summary>按项目和组延迟展开服务器，复用工作台的包、访问地址、服务及文件任务。</summary>
internal sealed partial class TrayMenu
{
    /// <summary>限制超长列表一次创建的控件数，按范围分层展示所有项目。</summary>
    /// <typeparam name="T">列表元素类型。</typeparam>
    /// <param name="list">当前菜单。</param>
    /// <param name="values">当前层的全部资源。</param>
    /// <param name="make">生成单行的工厂。</param>
    void Page<T>(ItemCollection list, T[] values, Func<T, Ui.MenuItem> make)
    {
        if (values.Length <= 16)
        {
            foreach (var value in values)
                list.Add(make(value));
            return;
        }
        int size = Math.Max(16, (values.Length + 15) / 16);
        for (int start = 0; start < values.Length; start += size)
        {
            int first = start, end = Math.Min(start + size, values.Length);
            list.Add(Branch(Symbol.Folder20, $"{first + 1} – {end}", children => Page(children, values[first..end], make)));
        }
    }

    /// <summary>全部项目独立于当前筛选，按实际组名合并子树。</summary>
    /// <param name="list">服务器菜单。</param>
    void Servers(ItemCollection list) => Page(list, model.TrayServers.GroupBy(s => s.Project).ToArray(),
        project => Branch(Symbol.Folder20, $"{project.Key}   ·   {project.Count()}", children => Groups(children, project.ToArray(), 0)));

    /// <summary>同层的直连主机和嵌套分组可同时显示。</summary>
    /// <param name="list">组菜单。</param>
    /// <param name="servers">该组全部服务器。</param>
    /// <param name="level">下一层路径段序号。</param>
    void Groups(ItemCollection list, Target[] servers, int level)
    {
        var groups = servers.GroupBy(s => s.GroupPath.Split('/').ElementAtOrDefault(level) ?? "").ToArray();
        Page(list, groups.Where(g => level == 0 || g.Key.Length > 0).ToArray(), group =>
            Branch(Symbol.Folder20, (group.Key == "" ? Translate("未分组", "Ungrouped") : group.Key) + "   ·   " + group.Count(),
                next => Groups(next, group.ToArray(), level + 1)));
        if (level > 0 && groups.FirstOrDefault(g => g.Key == "") is { } direct)
            Page(list, direct.ToArray(), server =>
            {
                var item = Branch(Symbol.Server20, $"{server.Name}   ·   {Display(server.State)}", actions => ServerActions(actions, server));
                item.ToolTip = $"{server.Host}:{server.Port}";
                if (item.Icon is Ui.SymbolIcon icon)
                    icon.Foreground = server.State is "离线" or "部署失败" or "操作失败" ? Brushes.IndianRed :
                        server.SshVerified ? Brushes.MediumSeaGreen : Brushes.Gray;
                return item;
            });
    }

    /// <summary>定位和展开对应服务器，所有页签保留工作台中原有连接门禁。</summary>
    /// <param name="server">菜单捕获的主机。</param>
    /// <param name="tab">目标页签。</param>
    /// <param name="test">是否即将开始 SSH 测试。</param>
    /// <returns>能否安全执行下一步。</returns>
    bool Locate(Target server, int tab, bool test = false)
    {
        if (!model.OpenTrayServer(server, tab, test))
            return false;
        if (window.Content is Workbench view)
            view.ServerPane.Servers.ScrollIntoView(model.SelectedRow);
        return true;
    }

    /// <summary>针对当前主机的访问、运维和部署菜单。</summary>
    /// <param name="list">当前主机菜单。</param>
    /// <param name="server">被右键菜单选中的服务器。</param>
    void ServerActions(ItemCollection list, Target server)
    {
        if (!model.TrayTargetExists(server))
            return;
        var packages = model.TrayPackages(server);
        list.Add(Action(Symbol.Desktop20, Translate("服务器信息", "Server details"), () => { Locate(server, 0); return Task.CompletedTask; }));
        var test = Action(Symbol.PlugConnected20, Translate("测试连接", "Test connection"),
            () => Locate(server, 0, true) ? model.TestAsync(server) : Task.CompletedTask);
        test.IsEnabled = !model.IsBusy(server);
        list.Add(test);
        list.Add(Action(Symbol.DataLine20, Translate("资源监控", "Resources"), () => { Locate(server, 1); return Task.CompletedTask; }));
        list.Add(Action(Symbol.WindowConsole20, Translate("命令台", "Terminal"), () => { Locate(server, 5); return Task.CompletedTask; }));
        list.Add(Action(Symbol.Folder20, Translate("磁盘", "Disks"), () => { Locate(server, 6); return Task.CompletedTask; }));
        var web = packages.Where(p => p.GetVisitAddress(server.Host) != null).ToArray();
        if (web.Length > 0 && server.State != "离线")
            list.Add(Branch(Symbol.Open20, Translate("浏览器访问", "Open in browser"), urls =>
                Page(urls, web, p => Action(Symbol.Globe20, p.Name + " · " + p.GetVisitAddress(server.Host),
                    () => model.OpenTrayPackageAsync(p.Id, server, "visit")))));
        list.Add(new Separator());
        string deploy = server.LastDeployment is DeploymentOutcome.Failed or DeploymentOutcome.Succeeded ?
            Translate("重新部署", "Redeploy") : Translate("开始部署", "Deploy");
        var start = Action(Symbol.CloudArrowUp20, deploy,
            () => Locate(server, 0) ? model.DeployFromTrayAsync(server, deploy) : Task.CompletedTask);
        start.IsEnabled = model.CanDeploy(server) && packages.Length > 0;
        list.Add(start);
        if (server.LastDeployment == DeploymentOutcome.Running &&
            model.GetTrayTasks().FirstOrDefault(t => ReferenceEquals(t.Server, server) && t.IsDeployment) is { CanCancel: true } task)
            list.Add(Action(Symbol.Stop20, Translate("停止部署", "Stop deployment"), () => ControlTaskAsync(task, "cancel")));
        list.Add(Branch(Symbol.Settings20, Translate("服务管理与日志", "Services and logs"), services =>
            Page(services, packages, package => Branch(Symbol.Box20, package.Name, commands =>
                model.AddTrayServices(server, package, (key, label, execute) => commands.Add(Action(ServiceIcon(key), label, execute))))),
            packages.Length > 0 && server.State != "离线" && !model.IsBusy(server)));
        list.Add(Action(Symbol.Edit20, Translate("编辑服务器", "Edit server"), () =>
        {
            if (Locate(server, 0))
                model.EditCommand.Execute(null);
            return Task.CompletedTask;
        }));
    }

    /// <summary>为工作台现有服务操作匹配图标。</summary>
    /// <param name="key">工作台图标键。</param>
    /// <returns>对应的 Fluent 符号。</returns>
    static Symbol ServiceIcon(string key) => key switch
    {
        "play" => Symbol.Play20,
        "square" => Symbol.Stop20,
        "rotate-cw" or "refresh-cw" => Symbol.ArrowClockwise20,
        "toggle-right" => Symbol.CheckboxChecked20,
        "toggle-left" => Symbol.CheckboxUnchecked20,
        "file-cog" => Symbol.Settings20,
        "info" => Symbol.Info20,
        "activity" => Symbol.DataLine20,
        _ => Symbol.DocumentText20
    };

    /// <summary>目录共享包仅允许编辑；当前服务器已关联的包可切换服务和打开网页。</summary>
    /// <param name="list">部署包菜单。</param>
    void Packages(ItemCollection list)
    {
        var server = model.Current;
        Page(list, model.PackageRows.ToArray(), row =>
        {
            var package = row.Package;
            return Branch(row.IsActive ? Symbol.CheckmarkCircle20 : Symbol.Box20, package.Name + "   ·   " + package.Version, actions =>
            {
                if (server != null && server.PackageIds.Contains(package.Id))
                {
                    actions.Add(Action(Symbol.Server20, Translate("选为当前服务", "Select service") + " · " + server.Name,
                        () => model.OpenTrayPackageAsync(package.Id, server, "select")));
                    if (server.State != "离线" && row.EffectivePackage.GetVisitAddress(server.Host) is { } url)
                        actions.Add(Action(Symbol.Open20, url.AbsoluteUri, () => model.OpenTrayPackageAsync(package.Id, server, "visit")));
                }
                actions.Add(Action(Symbol.Edit20, Translate("编辑部署包", "Edit package"), () => model.OpenTrayPackageAsync(package.Id, null, "edit")));
            });
        });
    }

    /// <summary>构造桌面提示进度行，未知进度只显示阶段。</summary>
    /// <param name="task">部署或传输。</param>
    /// <returns>含目标、名称、阶段和真实进度的文字。</returns>
    internal static string Progress(TrayTaskInfo task) =>
        $"{task.Server.Name} · {task.Name} · {task.Stage}" + (task.Percent is int p ? $" {p}%" : "");

    /// <summary>任务展开时从原始会话获取快照，状态改变后使过期操作失效。</summary>
    /// <param name="list">任务菜单项。</param>
    /// <param name="deployment">是否显示部署任务。</param>
    void Tasks(ItemCollection list, bool deployment)
    {
        var tasks = model.GetTrayTasks().Where(t => t.IsDeployment == deployment).ToArray();
        Page(list, tasks, TaskItem);
        if (!deployment && model.Current is { } current)
            list.Add(Action(Symbol.Folder20, Translate("查看传输队列", "View transfer queue") + " · " + current.Name,
                () => { Locate(current, 6); return Task.CompletedTask; }));
    }

    /// <summary>按原始服务器、操作和队列行定位任务，操作权限变化时旧菜单立即失效。</summary>
    /// <param name="task">展开菜单时捕获的任务。</param>
    /// <param name="tasks">最新的任务快照。</param>
    /// <returns>可继续使用原操作的任务，失效时为空。</returns>
    static TrayTaskInfo? CurrentTask(TrayTaskInfo task, IReadOnlyList<TrayTaskInfo> tasks) =>
        tasks.FirstOrDefault(next => ReferenceEquals(next.Server, task.Server) && next.Operation == task.Operation &&
            next.Row == task.Row && next.IsDeployment == task.IsDeployment && next.CanResume == task.CanResume &&
            next.CanPause == task.CanPause && next.CanCancel == task.CanCancel);

    /// <summary>点击时再次校验，避免在两次定时刷新之间弹出旧任务的确认框。</summary>
    /// <param name="task">菜单绑定的操作。</param>
    /// <param name="action">暂停、继续或停止。</param>
    /// <returns>仍有效的任务控制请求。</returns>
    Task ControlTaskAsync(TrayTaskInfo task, string action) =>
        CurrentTask(task, model.GetTrayTasks()) is { } current ? model.ControlTrayTaskAsync(current, action) : Task.CompletedTask;

    /// <summary>构造单个任务的动态进度条和受原任务身份保护的操作。</summary>
    /// <param name="task">创建菜单时的任务。</param>
    /// <returns>任务子菜单。</returns>
    internal Ui.MenuItem TaskItem(TrayTaskInfo task)
    {
        bool expired = false;
        var item = Branch(task.IsDeployment ? Symbol.CloudArrowUp20 : Symbol.ArrowSwap20, Progress(task), actions =>
        {
            actions.Add(Action(Symbol.Window20, task.IsDeployment ? Translate("查看部署", "View deployment") : Translate("查看传输队列", "View transfer queue"),
                () => { Locate(task.Server, task.IsDeployment ? 0 : 6); return Task.CompletedTask; }));
            if (expired)
                return;
            if (task.CanPause)
                actions.Add(Action(Symbol.Pause20, Translate("暂停传输", "Pause transfer"), () => ControlTaskAsync(task, "pause"), false));
            if (task.CanResume)
                actions.Add(Action(Symbol.Play20, Translate("继续传输", "Resume transfer"), () => ControlTaskAsync(task, "resume")));
            if (task.CanCancel)
                actions.Add(Action(Symbol.Stop20, Translate("停止任务", "Stop task"), () => ControlTaskAsync(task, "cancel")));
        });
        var title = new TextBlockEx { TextTrimming = TextTrimming.CharacterEllipsis };
        var detail = new TextBlockEx { FontSize = 12, Opacity = .8, VerticalAlignment = VerticalAlignment.Bottom, TextTrimming = TextTrimming.CharacterEllipsis };
        var fill = new Border { Background = Brushes.DodgerBlue, HorizontalAlignment = HorizontalAlignment.Left };
        var track = new Border { Height = 3, VerticalAlignment = VerticalAlignment.Center, Child = fill };
        track.SetResourceReference(Border.BackgroundProperty, "DividerStrokeColorDefaultBrush");
        fill.SetResourceReference(Border.BackgroundProperty, "SystemFillColorSuccessBrush");
        // 进度条及速率按阶段出现，保持行高稳定以免鼠标落到相邻任务。
        var header = new Grid { Width = 300, Height = 44, Margin = new Thickness(0, 4, 0, 4) };
        header.Children.Add(title);
        header.Children.Add(track);
        header.Children.Add(detail);
        item.Header = header;
        void Render(TrayTaskInfo? current)
        {
            if (current == null && item.Items[0] is Ui.MenuItem view)
            {
                // 保留安全的查看入口，禁用操作前将其焦点留在同一子菜单。
                foreach (var action in item.Items.OfType<Ui.MenuItem>().Skip(1))
                {
                    if (action.IsKeyboardFocusWithin)
                        view.Focus();
                    action.IsEnabled = false;
                }
            }
            expired = current == null;
            title.Text = current == null ? Translate("状态已变更，请重新展开", "Status changed. Reopen this menu.") : Progress(current);
            System.Windows.Automation.AutomationProperties.SetName(item, title.Text);
            item.ToolTip = title.Text.Length > 38 ? title.Text : null;
            track.Visibility = current?.Percent == null ? Visibility.Collapsed : Visibility.Visible;
            fill.Width = Math.Clamp(current?.Percent ?? 0, 0, 100) * 3;
            detail.Text = (current?.Size + "   " + current?.Speed).Trim();
            detail.Visibility = detail.Text == "" ? Visibility.Collapsed : Visibility.Visible;
            title.VerticalAlignment = detail.Text == "" && current?.Percent == null ? VerticalAlignment.Center : VerticalAlignment.Top;
        }
        Render(task);
        void UpdateTask(IReadOnlyList<TrayTaskInfo> current)
        {
            if (!expired && item.IsVisible)
                Render(CurrentTask(task, current));
        }
        item.Loaded += (_, _) => taskUpdates.Add(UpdateTask);
        item.Unloaded += (_, _) => taskUpdates.Remove(UpdateTask);
        return item;
    }
}
