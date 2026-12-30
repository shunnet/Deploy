using System.Diagnostics.CodeAnalysis;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Snet.Windows.Controls.tray.Controls;

namespace Snet.Deploy;

/// <summary>管理单个 Snet 托盘图标、状态徽标、通知和 Explorer 重启恢复。</summary>
internal sealed class TrayController : IDisposable
{
    readonly MainWindow window;
    readonly MainWindowModel model;
    readonly TrayMenu menu;
    readonly DispatcherTimer timer = new(DispatcherPriority.Background);
    readonly Dictionary<TrayIndicator, ImageSource> badges = [];
    readonly HwndSource? main;
    readonly uint taskbarCreated;
    NotifyIcon? icon;
    HwndSource? callback;
    bool disposed;

    /// <summary>绑定工作台的窗口消息与事件。图标独立于会随语言切换重建的内容。</summary>
    /// <param name="window">主窗口。</param>
    /// <param name="model">统一任务源。</param>
    internal TrayController(MainWindow window, MainWindowModel model)
    {
        this.window = window;
        this.model = model;
        menu = new TrayMenu(window, model);
        main = PresentationSource.FromVisual(window) as HwndSource;
        taskbarCreated = TrayShell.RegisterMessage("TaskbarCreated");
        main?.AddHook(HandleWindow);
        model.TrayNoticeRaised += ShowNotice;
        timer.Interval = TimeSpan.FromSeconds(2);
        timer.Tick += Refresh;
    }

    /// <summary>注册图标并核实 Shell 已接收。Snet 的注册标记本身不检查 Shell 的返回值。</summary>
    /// <returns>当前图标可以供用户唤醒应用。</returns>
    internal bool Register()
    {
        if (disposed)
            return false;
        try
        {
            ReleaseIcon();
            var existing = PresentationSource.CurrentSources.OfType<HwndSource>().ToHashSet();
            icon = new NotifyIcon
            {
                Menu = menu.Root, MenuFontSize = 13, TooltipText = model.Version,
                FocusOnLeftClick = false, MenuOnRightClick = true, Icon = window.Icon
            };
            icon.LeftClick += OnLeftClick;
            icon.RightClick += OnRightClick;
            icon.Register();
            // Snet 26.357 的控件由内部管理器持有回调窗口，公开属性可能为空。
            callback = icon.HookWindow ?? PresentationSource.CurrentSources.OfType<HwndSource>()
                .FirstOrDefault(source => !existing.Contains(source) && source.GetType().Name == "TrayHandler");
            if (!Available())
                throw new InvalidOperationException(Translate("通知区域不可用，保留主窗口。", "Notification area unavailable. Keeping the window visible."));
            callback!.AddHook(HandleBalloon);
            Refresh(null, EventArgs.Empty);
            timer.Start();
            return true;
        }
        catch (Exception ex)
        {
            ReleaseIcon();
            model.TrayWarning(ex.Message);
            if (model.InTray)
                window.RestoreFromTray();
            return false;
        }
    }

    /// <summary>关闭到托盘之前校验通知区域，图标丢失时尝试重新创建。</summary>
    /// <returns>是否允许进入后台。</returns>
    internal bool EnsureRegistered() => Available() || Register();

    /// <summary>在隐藏前验证实际注册状态。</summary>
    /// <returns>通知区域的图标是否存在。</returns>
    bool Available() => icon is { IsRegistered: true } && callback is { IsDisposed: false } &&
        new TrayShell(callback.Handle, icon.Id).Send();

    /// <summary>在工作台线程显示系统通知，通知失败不改变任务的实际结果。</summary>
    /// <param name="notice">经设置筛选、去重和合并的结果。</param>
    void ShowNotice(TrayNotice notice)
    {
        if (!disposed && EnsureRegistered())
            new TrayShell(callback!.Handle, icon!.Id, notice).Send();
    }

    /// <summary>只从内存刷新状态，图标和提示内容改变后才更新 Shell。</summary>
    /// <param name="sender">后台优先级计时器。</param>
    /// <param name="e">刷新事件。</param>
    void Refresh(object? sender, EventArgs e)
    {
        if (disposed || icon == null)
            return;
        try
        {
            var status = model.GetTrayStatus();
            var image = model.TraySettings.DynamicIcon ? GetBadge(status.Indicator) : window.Icon;
            if (icon.Icon != image)
                icon.Icon = image;
            string tip = model.Version + "\n" + TrayMenu.Summary(status);
            if (status.Deploying + status.Transferring > 0 && model.GetActiveTrayTask() is { } active)
                tip += "\n" + TrayMenu.Progress(active);
            tip = TrayShell.Limit(tip, 127);
            if (icon.TooltipText != tip)
                icon.TooltipText = tip;
            if (menu.Root.IsOpen)
                menu.Update();
            var interval = TimeSpan.FromSeconds(status.Deploying + status.Transferring > 0 ? 1 : 3);
            if (timer.Interval != interval)
                timer.Interval = interval;
        }
        catch (Exception ex)
        {
            timer.Stop();
            model.TrayWarning(ex.Message);
            if (model.InTray)
                window.RestoreFromTray();
        }
    }

    /// <summary>在原有应用图标右下角绘制状态点，按状态缓存冻结位图。</summary>
    /// <param name="indicator">按优先级选择的状态。</param>
    /// <returns>可复用的 Pbgra32 图像。</returns>
    internal ImageSource GetBadge(TrayIndicator indicator)
    {
        if (badges.TryGetValue(indicator, out var cached))
            return cached;
        Brush color = indicator switch
        {
            TrayIndicator.Error => Brushes.Tomato,
            TrayIndicator.Deploying => Brushes.DeepSkyBlue,
            TrayIndicator.Transfer => Brushes.Gold,
            TrayIndicator.Online => Brushes.LimeGreen,
            _ => Brushes.Silver
        };
        var drawing = new DrawingVisual();
        using (var context = drawing.RenderOpen())
        {
            context.DrawImage(window.Icon, new Rect(0, 0, 32, 32));
            context.DrawEllipse(color, new Pen(Brushes.Black, 1.5), new Point(24, 24), 6.8, 6.8);
        }
        var image = new RenderTargetBitmap(32, 32, 96, 96, PixelFormats.Pbgra32);
        image.Render(drawing);
        image.Freeze();
        return badges[indicator] = image;
    }

    /// <summary>左键还原窗口。</summary>
    /// <param name="sender">Snet 通知图标。</param>
    /// <param name="e">点击事件。</param>
    void OnLeftClick([NotNull] NotifyIcon sender, RoutedEventArgs e) => window.RestoreFromTray();

    /// <summary>右键弹出前重新读取当前语言、项目与命令状态。</summary>
    /// <param name="sender">Snet 通知图标。</param>
    /// <param name="e">点击事件。</param>
    void OnRightClick([NotNull] NotifyIcon sender, RoutedEventArgs e) => menu.Build();

    /// <summary>资源管理器重启后在消息循环之外重建图标。</summary>
    /// <param name="hwnd">主窗口句柄。</param>
    /// <param name="msg">系统消息号。</param>
    /// <param name="wParam">消息参数。</param>
    /// <param name="lParam">附加参数。</param>
    /// <param name="handled">保留默认处理。</param>
    /// <returns>默认消息结果。</returns>
    nint HandleWindow(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        if (!disposed && taskbarCreated != 0 && msg == taskbarCreated)
            window.Dispatcher.InvokeAsync(() => Register(), DispatcherPriority.Background);
        return 0;
    }

    /// <summary>单击 Windows 通知时恢复主窗口。</summary>
    /// <param name="hwnd">托盘回调句柄。</param>
    /// <param name="msg">Snet 回调消息。</param>
    /// <param name="wParam">图标编号。</param>
    /// <param name="lParam">系统托盘事件。</param>
    /// <param name="handled">保留 Snet 默认处理。</param>
    /// <returns>默认消息结果。</returns>
    nint HandleBalloon(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        if (!disposed && msg == 0x800 && lParam == 0x405)
            window.RestoreFromTray();
        return 0;
    }

    /// <summary>解绑点击回调并移除 Snet 持有的托盘图标及隐藏窗口。</summary>
    void ReleaseIcon()
    {
        timer.Stop();
        menu.Root.IsOpen = false;
        if (callback is { IsDisposed: false })
            callback.RemoveHook(HandleBalloon);
        if (icon != null)
        {
            icon.LeftClick -= OnLeftClick;
            icon.RightClick -= OnRightClick;
            icon.Dispose();
            icon = null;
        }
        if (callback is { IsDisposed: false })
            callback.Dispose();
        callback = null;
    }

    /// <summary>解除所有全局事件和窗口钩子，确保进程退出后不残留图标。</summary>
    public void Dispose()
    {
        if (disposed)
            return;
        disposed = true;
        model.TrayNoticeRaised -= ShowNotice;
        if (main is { IsDisposed: false })
            main.RemoveHook(HandleWindow);
        timer.Tick -= Refresh;
        ReleaseIcon();
    }
}
