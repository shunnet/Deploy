using System.Windows.Controls;
using System.Windows.Media;
using Snet.Windows.Controls.property.wpf;
using Symbol = Wpf.Ui.Controls.SymbolRegular;

namespace Snet.Deploy;

/// <summary>沿用 Daq 的 Snet 通知区域菜单，展开时才创建所需层级。</summary>
internal sealed partial class TrayMenu
{
    readonly MainWindow window;
    readonly MainWindowModel model;
    readonly HashSet<Action<IReadOnlyList<TrayTaskInfo>>> taskUpdates = [];

    /// <summary>承载 WPF-UI 菜单项的 Snet 托盘上下文菜单。</summary>
    internal ContextMenu Root { get; }

    /// <summary>从当前主题继承弹出层与文字配色。</summary>
    /// <param name="window">工作台窗口。</param>
    /// <param name="model">工作台命令与状态。</param>
    internal TrayMenu(MainWindow window, MainWindowModel model)
    {
        this.window = window;
        this.model = model;
        Root = new ContextMenu { FontSize = 13, MinWidth = 268, MaxHeight = SystemParameters.WorkArea.Height - 16 };
        Root.SetResourceReference(FrameworkElement.StyleProperty, "UiContextMenu");
        ObserveMenu();
        Root.Closed += (_, e) =>
        {
            if (!ReferenceEquals(e.OriginalSource, Root) || Root.IsOpen)
                return;
            taskUpdates.Clear();
            Root.Items.Clear();
        };
    }

    /// <summary>仅在鼠标悬停托盘图标时显示的统计文本。</summary>
    /// <param name="status">本地状态计数。</param>
    /// <returns>单行状态摘要。</returns>
    internal static string Summary(TrayStatus status) => Translate(
        $"在线 {status.Online}/{status.Total}   ·   部署 {status.Deploying}   ·   传输 {status.Transferring}   ·   异常 {status.Failed}",
        $"{status.Online}/{status.Total} online   ·   {status.Deploying} deploying   ·   {status.Transferring} transfers   ·   {status.Failed} alerts");

    /// <summary>在打开菜单时重建顶层，避免隐藏时持有过期服务器对象。</summary>
    internal void Build()
    {
        // 重复收到托盘右键消息时，保留当前菜单、鼠标捕获和键盘焦点。
        if (Root.IsOpen)
            return;
        taskUpdates.Clear();
        Root.Items.Clear();
        var top = Item(Symbol.Desktop20, model.Version, window.RestoreFromTray);
        top.Header = new TextBlockEx { Text = model.Version, FontWeight = FontWeights.SemiBold, FontSize = 14 };
        Root.Items.Add(top);
        Root.Items.Add(Item(Symbol.Window20, Translate("显示主窗口", "Show main window"), window.RestoreFromTray));
        Root.Items.Add(Divider());
        Root.Items.Add(Branch(Symbol.Server20, Translate("服务器", "Servers"), Servers, model.TrayServers.Count > 0));
        Root.Items.Add(Branch(Symbol.Box20, Translate("部署包", "Packages"), Packages, model.PackageRows.Count > 0));
        Root.Items.Add(Branch(Symbol.CloudArrowUp20, Translate("部署任务", "Deployments"), list => Tasks(list, true)));
        Root.Items.Add(Branch(Symbol.ArrowSwap20, Translate("文件传输", "File transfers"), list => Tasks(list, false)));
        Root.Items.Add(Action(Symbol.Flash20, Translate("批量运维", "Batch maintenance"), () => model.MaintenanceCommand.ExecuteAsync(null)));
        Root.Items.Add(Item(Symbol.TextBulletListLtr20, Translate("运行日志", "Activity log"), () =>
        {
            window.RestoreFromTray();
            if (window.Content is Workbench workbench)
            {
                workbench.ActivityGroup.BringIntoView();
                workbench.OutputBox.Focus();
            }
        }));
        Root.Items.Add(Divider());
        Root.Items.Add(Setting(Translate("消息通知", "Notifications"), model.TraySettings.Notifications, p => p with { Notifications = !p.Notifications }));
        Root.Items.Add(Branch(Symbol.Settings20, Translate("托盘设置", "Tray settings"), Settings));
        Root.Items.Add(Divider());
        Root.Items.Add(Item(Symbol.Power20, Translate("退出程序", "Exit"), window.ExitFromTray));
    }

    /// <summary>更新展开中的进度，不重建悬停项或抢占键盘焦点。</summary>
    internal void Update()
    {
        if (!Root.IsOpen || taskUpdates.Count == 0)
            return;
        var tasks = model.GetTrayTasks();
        // 任务失效时切换焦点可能使子项卸载，按本次可见行的快照刷新。
        foreach (var update in taskUpdates.ToArray())
            update(tasks);
    }

    /// <summary>仅为可见的菜单分组创建分隔线，延迟加载的占位项不占用分组留白。</summary>
    /// <returns>使用托盘专用间距和当前主题颜色的分隔线。</returns>
    static Separator Divider() => new() { Style = (Style)Application.Current.FindResource("TrayDivider") };

    /// <summary>统一图标列、命令、文本省略与键盘提示。</summary>
    /// <param name="icon">WPF-UI 矢量图标。</param>
    /// <param name="label">本地化菜单名称。</param>
    /// <param name="action">可选的界面操作。</param>
    /// <returns>采用工作台主题的菜单项。</returns>
    static Ui.MenuItem Item(Symbol icon, string label, Action? action = null)
    {
        var item = new Ui.MenuItem
        {
            Header = new TextBlockEx { Text = label, MaxWidth = 360, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center },
            Icon = new Ui.SymbolIcon { Symbol = icon, FontSize = 16 },
            VerticalContentAlignment = VerticalAlignment.Center, MinHeight = 32, Padding = new Thickness(0)
        };
        System.Windows.Automation.AutomationProperties.SetName(item, label);
        if (label.Length > 38)
            item.ToolTip = label;
        if (action != null)
            item.Command = new RelayCommand(action);
        item.Loaded += static (sender, _) =>
        {
            if (sender is not Ui.MenuItem control)
                return;
            if (control.Template?.FindName("Chevron", control) is Ui.SymbolIcon chevron)
                chevron.Margin = new Thickness(0);
            if (control.Template?.FindName("Header", control) is ContentPresenter presenter)
                presenter.VerticalAlignment = VerticalAlignment.Center;
            TrayPlacement.Attach(control);
        };
        return item;
    }

    /// <summary>只在展开时填充子项，忽略子菜单向上冒泡的事件。</summary>
    /// <param name="icon">图标。</param>
    /// <param name="label">标题。</param>
    /// <param name="populate">子项生成操作。</param>
    /// <param name="enabled">是否有可用内容。</param>
    /// <returns>可展开的菜单项。</returns>
    Ui.MenuItem Branch(Symbol icon, string label, Action<ItemCollection> populate, bool enabled = true)
    {
        var branch = Item(icon, label);
        branch.IsEnabled = enabled;
        branch.Items.Add(new Separator());
        bool populated = false;
        branch.SubmenuClosed += (_, e) =>
        {
            if (ReferenceEquals(e.OriginalSource, branch) && !branch.IsSubmenuOpen)
                populated = false;
        };
        branch.SubmenuOpened += (_, e) =>
        {
            if (!ReferenceEquals(e.OriginalSource, branch) || !branch.IsSubmenuOpen || populated)
                return;
            populated = true;
            // WPF 在子项瞬间变空时会主动关闭 Popup。先加入新项再移除旧项。
            int previous = branch.Items.Count;
            try { populate(branch.Items); }
            catch (Exception error) { model.TrayWarning(error.Message); }
            if (branch.Items.Count == previous)
            {
                var empty = Item(Symbol.Info20, Translate("暂无记录", "No items"));
                empty.IsEnabled = false;
                branch.Items.Add(empty);
            }
            for (int index = 0; index < previous; index++)
                branch.Items.RemoveAt(0);
        };
        return branch;
    }

    /// <summary>在工作台中派发业务命令，设置切换不打断后台用户。</summary>
    /// <param name="icon">图标。</param>
    /// <param name="label">本地化标题。</param>
    /// <param name="execute">业务命令。</param>
    /// <param name="activate">是否恢复窗口并核实对话框状态。</param>
    /// <returns>带异常保护及防重入的菜单项。</returns>
    Ui.MenuItem Action(Symbol icon, string label, Func<Task> execute, bool activate = true)
    {
        var item = Item(icon, label);
        item.Command = new AsyncRelayCommand(async () =>
        {
            try
            {
                if (activate)
                    window.RestoreFromTray();
                if (window.TrayAvailable)
                    await execute();
            }
            catch (Exception error)
            {
                window.RestoreFromTray();
                model.TrayWarning(error.Message);
            }
        });
        return item;
    }

    /// <summary>根据点击时的最新偏好更新单个设置。</summary>
    /// <param name="label">设置名称。</param>
    /// <param name="on">当前是否选中。</param>
    /// <param name="change">基于最新设置的修改。</param>
    /// <returns>开关菜单项。</returns>
    Ui.MenuItem Setting(string label, bool on, Func<TrayPreferences, TrayPreferences> change) =>
        Action(on ? Symbol.CheckboxChecked20 : Symbol.CheckboxUnchecked20, label,
            () => model.UpdateTraySettingsAsync(change(model.TraySettings)), false);

    /// <summary>托盘行为、启动方式与分项通知偏好。</summary>
    /// <param name="list">设置菜单集合。</param>
    void Settings(ItemCollection list)
    {
        var s = model.TraySettings;
        list.Add(Setting(Translate("关闭到托盘", "Close to tray"), s.CloseToTray, p => p with { CloseToTray = !p.CloseToTray }));
        list.Add(Setting(Translate("最小化到托盘", "Minimize to tray"), s.MinimizeToTray, p => p with { MinimizeToTray = !p.MinimizeToTray }));
        list.Add(Setting(Translate("动态状态图标", "Dynamic status badge"), s.DynamicIcon, p => p with { DynamicIcon = !p.DynamicIcon }));
        list.Add(Divider());
        list.Add(Setting(Translate("登录 Windows 时启动", "Start at Windows sign-in"), s.StartWithWindows, p => p with { StartWithWindows = !p.StartWithWindows }));
        list.Add(Setting(Translate("启动时隐藏主窗口", "Start hidden"), s.StartHidden, p => p with { StartHidden = !p.StartHidden }));
        list.Add(Setting(Translate("单实例运行（下次启动生效）", "Single instance (next launch)"), s.SingleInstance, p => p with { SingleInstance = !p.SingleInstance }));
        list.Add(Divider());
        list.Add(Setting(Translate("部署成功通知", "Deployment succeeded"), s.NotifyDeploymentSuccess, p => p with { NotifyDeploymentSuccess = !p.NotifyDeploymentSuccess }));
        list.Add(Setting(Translate("部署失败通知", "Deployment failed"), s.NotifyDeploymentFailure, p => p with { NotifyDeploymentFailure = !p.NotifyDeploymentFailure }));
        list.Add(Setting(Translate("文件传输通知", "File transfers"), s.NotifyTransfer, p => p with { NotifyTransfer = !p.NotifyTransfer }));
        list.Add(Setting(Translate("连接中断通知", "Disconnected"), s.NotifyDisconnect, p => p with { NotifyDisconnect = !p.NotifyDisconnect }));
        list.Add(Setting(Translate("连接恢复通知", "Reconnected"), s.NotifyReconnect, p => p with { NotifyReconnect = !p.NotifyReconnect }));
    }
}
