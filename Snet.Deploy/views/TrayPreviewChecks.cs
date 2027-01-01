using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Snet.Windows.Controls.property.wpf;

namespace Snet.Deploy;

/// <summary>仅在离线模式下验证真实 Snet 菜单模板、托盘偏好与跨项目导航。</summary>
internal static class TrayPreviewChecks
{
    /// <summary>使用演示工作台构造菜单，不向 Shell 注册图标或修改系统启动项。</summary>
    /// <param name="window">演示窗口。</param>
    /// <param name="model">独立工作区。</param>
    /// <returns>弹层布局和命令验证的异步任务。</returns>
    internal static async Task RunAsync(MainWindow window, MainWindowModel model)
    {
        var menu = new TrayMenu(window, model);
        var settings = model.TraySettings;
        var original = model.Current!;
        var query = model.Query;
        int tab = model.Tab;
        var project = model.Project;
        try
        {
            using var controller = new TrayController(window, model);
            foreach (var state in Enum.GetValues<TrayIndicator>())
            {
                if (controller.GetBadge(state) is not BitmapSource { PixelWidth: 32, IsFrozen: true } icon ||
                    !ReferenceEquals(icon, controller.GetBadge(state)))
                    throw new InvalidOperationException("Tray badge cache");
            }
            menu.Build();
            var root = menu.Root;
            root.PlacementTarget = window;
            root.Placement = PlacementMode.Center;
            root.IsOpen = true;
            await MenuPreviewChecks.WaitAsync("Tray root", () => root.IsOpen && root.IsVisible &&
                root.Items.OfType<Ui.MenuItem>().All(entry => entry.IsLoaded && entry.IsVisible && entry.ActualHeight >= 30),
                () => $"open={root.IsOpen}, count={root.Items.Count}");
            var entries = root.Items.OfType<Ui.MenuItem>().ToArray();
            if (!root.IsOpen || entries.Length != 11 || entries.Any(entry => entry.Icon == null || entry.ActualHeight < 30))
                throw new InvalidOperationException("Tray root menu");
            CheckDividers(root, 3);
            if (entries[0].Header is not TextBlockEx title || title.Text != model.Version ||
                PreviewChecks.Descendants(root).OfType<TextBlockEx>().Any(text => text.Text == TrayMenu.Summary(model.GetTrayStatus())))
                throw new InvalidOperationException("Tray statistics belong only in the tooltip");
            PreviewChecks.Capture((FrameworkElement)VisualTreeHelper.GetChild(root, 0), "tray.png");
            var options = await ExpandAsync(entries[9]);
            CheckDividers(entries[9], 2);
            if (options.Length != 11 || !options[0].IsVisible || !entries[9].IsSubmenuOpen)
                throw new InvalidOperationException($"Tray settings count={options.Length} menu={root.IsOpen} expanded={entries[9].IsSubmenuOpen} visible={options.FirstOrDefault()?.IsVisible}");
            PreviewChecks.Capture((FrameworkElement)((Popup)entries[9].Template.FindName("Popup", entries[9])).Child, "tray-settings.png");
            foreach (var option in options.Append(entries[8]))
                await ((IAsyncRelayCommand)option.Command).ExecuteAsync(null);
            if (model.TraySettings == settings || model.TraySettings.Notifications == settings.Notifications ||
                model.TraySettings.StartHidden == settings.StartHidden || model.TraySettings.CloseToTray == settings.CloseToTray)
                throw new InvalidOperationException("Tray settings command");
            await model.UpdateTraySettingsAsync(settings);
            await CollapseAsync(entries[9]);
            var projects = await ExpandAsync(entries[2]);
            var groups = await ExpandAsync(projects[0]);
            var hosts = await ExpandAsync(groups[0]);
            var actions = await ExpandAsync(hosts[0]);
            CheckDividers(hosts[0], 1);
            if (actions.Length < 8)
                throw new InvalidOperationException("Tray server actions");
            var packages = await ExpandAsync(actions[^2]);
            var services = await ExpandAsync(packages[0]);
            if (packages[0].Template.FindName("SubmenuBorder", packages[0]) is not FrameworkElement border ||
                Math.Max(border.Margin.Top, border.Margin.Bottom) >= packages[0].ActualHeight / 2)
                throw new InvalidOperationException("Tray popup shadow intercepts the parent row");
            if (services.Length != 11 || services.Any(item => item.Command == null))
                throw new InvalidOperationException("Tray service commands");
            menu.Build();
            if (!root.IsOpen || !entries.SequenceEqual(root.Items.OfType<Ui.MenuItem>()) ||
                !packages[0].IsSubmenuOpen || !services[0].IsVisible)
                throw new InvalidOperationException("Repeated tray request replaced an open submenu");
            await CollapseAsync(entries[2]);
            var deployments = await ExpandAsync(entries[4]);
            menu.Update();
            if (deployments.Length != model.GetTrayStatus().Deploying || deployments.Any(item => !item.IsEnabled))
                throw new InvalidOperationException("Tray deployments");
            await CheckTaskChangeAsync(menu, model, entries[4]);
            await CollapseAsync(entries[4]);
            var refreshed = await ExpandAsync(entries[4]);
            if (refreshed.Length != deployments.Length || ReferenceEquals(deployments[0], refreshed[0]) || !refreshed[0].IsEnabled)
                throw new InvalidOperationException("Reopened task menu did not refresh its snapshot");
            await CollapseAsync(entries[4]);
            var catalog = await ExpandAsync(entries[3]);
            if (catalog.Length != model.PackageRows.Count)
                throw new InvalidOperationException("Tray packages");
            var commands = await ExpandAsync(catalog[0]);
            var taskCenter = entries[4].PointToScreen(new Point(entries[4].ActualWidth / 2, entries[4].ActualHeight / 2));
            foreach (var row in catalog.Concat(commands))
            {
                var local = row.PointFromScreen(taskCenter);
                if (new Rect(row.RenderSize).Contains(local))
                    throw new InvalidOperationException("Package menu obscured the deployments branch");
            }
            await CollapseAsync(entries[3]);
            var reopened = await ExpandAsync(entries[4]);
            menu.Build();
            menu.Update();
            await MenuPreviewChecks.WaitAsync("Tray switch after packages",
                () => root.IsOpen && entries[4].IsSubmenuOpen && reopened.All(child => child.IsVisible),
                () => $"root={root.IsOpen}, open={entries[4].IsSubmenuOpen}");
            try
            {
                if (!window.CaptureMouse())
                    throw new InvalidOperationException("Could not transfer tray menu capture");
            }
            finally { window.ReleaseMouseCapture(); }
            await MenuPreviewChecks.WaitAsync("Tray dismiss", () => !root.IsOpen && !root.IsVisible && root.Items.Count == 0,
                () => $"open={root.IsOpen}, count={root.Items.Count}");
            var target = model.TrayServers.Last(t => original.Project != t.Project);
            model.Project = model.Projects.First(scope => scope.Key == original.Project);
            model.Query = original.Host;
            if (!model.OpenTrayServer(target, 0) || !ReferenceEquals(model.SelectedRow?.Server, target) ||
                model.OpenTrayServer(target with { }, 0) || !ReferenceEquals(model.Current, target))
                throw new InvalidOperationException("Tray server navigation");
            model.SetTrayVisibility(true);
            model.SetTrayVisibility(false);
            if (model.Project.Key != target.Project || model.InTray || model.TrayPackages(target).Length != target.PackageIds.Length)
                throw new InvalidOperationException("Tray filter, visibility or linked package count");
        }
        finally
        {
            menu.Root.IsOpen = false;
            model.Project = project;
            model.Query = query;
            model.OpenTrayServer(original, tab);
            await model.UpdateTraySettingsAsync(settings);
        }
    }

    /// <summary>在实际展开的菜单中检查每条细线及其与上下两个操作行之间的留白。</summary>
    /// <param name="menu">包含可见分隔线的根菜单或菜单分支。</param>
    /// <param name="expected">本层应有的分隔线数量。</param>
    static void CheckDividers(ItemsControl menu, int expected)
    {
        var lines = menu.Items.OfType<Separator>().ToArray();
        if (lines.Length != expected)
            throw new InvalidOperationException($"Tray dividers: {lines.Length} / {expected}");
        foreach (var line in lines)
        {
            int index = menu.Items.IndexOf(line);
            var before = (Ui.MenuItem)menu.Items[index - 1];
            var after = (Ui.MenuItem)menu.Items[index + 1];
            double above = -before.TranslatePoint(new Point(0, before.ActualHeight), line).Y;
            double below = after.TranslatePoint(new Point(), line).Y - line.ActualHeight;
            if (!line.IsVisible || Math.Abs(line.ActualHeight - 1) > 0.5 || Math.Abs(line.ActualWidth - before.ActualWidth) > 1 ||
                Math.Abs(above - 4) > 1 || Math.Abs(below - 4) > 1 || Math.Abs(above - below) > 1)
                throw new InvalidOperationException($"Tray divider {index}: {line.RenderSize}, row {before.RenderSize}, gaps {above}/{below}");
        }
    }

    /// <summary>在任务详情已展开时模拟部署结束，验证刷新不移动当前行，也不保留过期操作。</summary>
    /// <param name="menu">真实托盘菜单。</param>
    /// <param name="model">离线演示工作台。</param>
    /// <param name="branch">展开中的部署任务分支。</param>
    /// <returns>验证旧任务失效且同名新任务未受影响的任务。</returns>
    static async Task CheckTaskChangeAsync(TrayMenu menu, MainWindowModel model, Ui.MenuItem branch)
    {
        // 演示任务没有真实的取消源。构造同一台服务器的上一批任务，模拟刷新前尚可操作的快照。
        await using var previous = new UiCancellation();
        var snapshot = model.GetTrayTasks().Single(task => task.IsDeployment);
        var item = menu.TaskItem(snapshot with { Operation = previous, CanCancel = true, Percent = 50, Size = "4 / 8 MiB" });
        branch.Items.Add(item);
        await MenuPreviewChecks.WaitAsync("Tray previous task", () => item.IsLoaded && item.IsVisible && item.ActualHeight > 0,
            () => $"open={branch.IsSubmenuOpen}, visible={item.IsVisible}");
        var actions = await ExpandAsync(item);
        if (actions.Length != 2 || !actions[1].IsEnabled || actions[1].Command == null)
            throw new InvalidOperationException("Expected an enabled stop action before task replacement");
        bool hadFocus = menu.Root.IsKeyboardFocusWithin;
        if (hadFocus && !actions[1].Focus())
            throw new InvalidOperationException("Could not focus the stop action");
        double height = item.ActualHeight;
        string label = System.Windows.Automation.AutomationProperties.GetName(item);
        menu.Update();
        await MenuPreviewChecks.WaitAsync("Tray completed task", () => menu.Root.IsOpen && item.IsSubmenuOpen &&
            item.ActualHeight == height && actions[0].IsVisible && actions[0].IsEnabled && !actions[1].IsEnabled &&
            (!hadFocus || actions[0].IsKeyboardFocusWithin) && label != System.Windows.Automation.AutomationProperties.GetName(item),
            () => $"root={menu.Root.IsOpen}, open={item.IsSubmenuOpen}, height={height}/{item.ActualHeight}, stop={actions[1].IsEnabled}");
    }

    /// <summary>切换到另一个分支前，等待原分支关闭并释放子弹层焦点。</summary>
    /// <param name="item">需要收起的顶层菜单项。</param>
    /// <returns>上一个菜单的内容已不可见的任务。</returns>
    static async Task CollapseAsync(Ui.MenuItem item)
    {
        item.IsSubmenuOpen = false;
        await MenuPreviewChecks.WaitAsync("Tray collapse " + System.Windows.Automation.AutomationProperties.GetName(item),
            () => !item.IsSubmenuOpen && item.Items.OfType<Ui.MenuItem>().All(child => !child.IsVisible),
            () => $"open={item.IsSubmenuOpen}, visible={item.Items.OfType<Ui.MenuItem>().Count(child => child.IsVisible)}");
    }

    /// <summary>逐层打开真实子菜单，校验子项未因异步布局或填充期间清空集合而折叠。</summary>
    /// <param name="item">父菜单项。</param>
    /// <returns>已经挂到可视树的子项。</returns>
    static async Task<Ui.MenuItem[]> ExpandAsync(Ui.MenuItem item)
    {
        if (System.Windows.Input.Keyboard.FocusedElement is System.Windows.Controls.ContextMenu or Ui.MenuItem)
            item.Focus();
        item.IsSubmenuOpen = true;
        await MenuPreviewChecks.WaitAsync("Tray submenu " + System.Windows.Automation.AutomationProperties.GetName(item),
            () => item.IsSubmenuOpen && item.Items.OfType<Ui.MenuItem>().Any() &&
                item.Items.OfType<Ui.MenuItem>().All(child => child.IsLoaded && child.IsVisible && child.ActualHeight >= 30),
            () => $"open={item.IsSubmenuOpen}, loaded={item.IsLoaded}, hover={item.IsMouseOver}, " +
                $"items={item.Items.Count}, visible={item.Items.OfType<Ui.MenuItem>().Count(child => child.IsVisible)}");
        return item.Items.OfType<Ui.MenuItem>().ToArray();
    }
}
