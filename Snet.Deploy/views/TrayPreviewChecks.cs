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
            await Task.Delay(500);
            var entries = root.Items.OfType<Ui.MenuItem>().ToArray();
            if (!root.IsOpen || entries.Length != 11 || entries.Any(entry => entry.Icon == null || entry.ActualHeight < 30))
                throw new InvalidOperationException("Tray root menu");
            if (entries[0].Header is not TextBlockEx title || title.Text != model.Version ||
                PreviewChecks.Descendants(root).OfType<TextBlockEx>().Any(text => text.Text == TrayMenu.Summary(model.GetTrayStatus())))
                throw new InvalidOperationException("Tray statistics belong only in the tooltip");
            PreviewChecks.Capture((FrameworkElement)VisualTreeHelper.GetChild(root, 0), "tray.png");
            entries[9].IsSubmenuOpen = true;
            await Task.Delay(400);
            var options = entries[9].Items.OfType<Ui.MenuItem>().ToArray();
            if (options.Length != 11 || !options[0].IsVisible || !entries[9].IsSubmenuOpen)
                throw new InvalidOperationException($"Tray settings count={options.Length} menu={root.IsOpen} expanded={entries[9].IsSubmenuOpen} visible={options.FirstOrDefault()?.IsVisible}");
            PreviewChecks.Capture((FrameworkElement)((Popup)entries[9].Template.FindName("Popup", entries[9])).Child, "tray-settings.png");
            foreach (var option in options.Append(entries[8]))
                await ((IAsyncRelayCommand)option.Command).ExecuteAsync(null);
            if (model.TraySettings == settings || model.TraySettings.Notifications == settings.Notifications ||
                model.TraySettings.StartHidden == settings.StartHidden || model.TraySettings.CloseToTray == settings.CloseToTray)
                throw new InvalidOperationException("Tray settings command");
            await model.UpdateTraySettingsAsync(settings);
            entries[9].IsSubmenuOpen = false;
            var projects = await ExpandAsync(entries[2]);
            var groups = await ExpandAsync(projects[0]);
            var hosts = await ExpandAsync(groups[0]);
            var actions = await ExpandAsync(hosts[0]);
            if (actions.Length < 8)
                throw new InvalidOperationException("Tray server actions");
            var packages = await ExpandAsync(actions[^2]);
            var services = await ExpandAsync(packages[0]);
            if (services.Length != 11 || services.Any(item => item.Command == null))
                throw new InvalidOperationException("Tray service commands");
            entries[2].IsSubmenuOpen = false;
            var deployments = await ExpandAsync(entries[4]);
            menu.Update();
            if (deployments.Length != model.GetTrayStatus().Deploying || deployments.Any(item => !item.IsEnabled))
                throw new InvalidOperationException("Tray deployments");
            entries[4].IsSubmenuOpen = false;
            var catalog = await ExpandAsync(entries[3]);
            if (catalog.Length != model.PackageRows.Count)
                throw new InvalidOperationException("Tray packages");
            root.IsOpen = false;
            await Task.Delay(100);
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

    /// <summary>逐层打开真实子菜单，校验子项未因异步布局或填充期间清空集合而折叠。</summary>
    /// <param name="item">父菜单项。</param>
    /// <returns>已经挂到可视树的子项。</returns>
    static async Task<Ui.MenuItem[]> ExpandAsync(Ui.MenuItem item)
    {
        item.IsSubmenuOpen = true;
        var elapsed = System.Diagnostics.Stopwatch.StartNew();
        while (elapsed.Elapsed < TimeSpan.FromSeconds(3))
        {
            await Task.Delay(50);
            var children = item.Items.OfType<Ui.MenuItem>().ToArray();
            if (item.IsSubmenuOpen && children.Length > 0 && children.All(child => child.IsLoaded && child.IsVisible && child.ActualHeight >= 30))
                return children;
        }
        throw new InvalidOperationException($"Tray submenu {System.Windows.Automation.AutomationProperties.GetName(item)} " +
            $"open={item.IsSubmenuOpen}, items={item.Items.Count}, visible={item.Items.OfType<Ui.MenuItem>().Count(child => child.IsVisible)}");
    }
}
