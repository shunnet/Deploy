using MaterialDesignThemes.Wpf;
using Snet.Windows.Core.handler;
using Snet.Windows.Core.@enum;
using System.ComponentModel;
using System.Windows.Media.Imaging;
using System.Windows.Controls;
using System.Windows.Media;

namespace Snet.Deploy;

/// <summary>工作台宿主，仅处理 WpfMUI 生命周期、主题和语言。</summary>
public partial class MainWindow : WindowBase
{
    bool displayedEnglish;
    bool waitingForViewSave;
    bool messageOpen;

    /// <summary>由 InjectionWpf 自动绑定的主窗口模型。</summary>
    MainWindowModel Model => (MainWindowModel)DataContext;

    /// <summary>初始化主窗口资源和会话，离线测试不读取实际服务器。</summary>
    /// <param name="options">应用启动参数。</param>
    public MainWindow(StartupOptions options)
    {
        InitializeComponent();
        // 离线回归先验证 XAML 设计尺寸，再主动缩到最小尺寸，不受构建机桌面大小影响。
        if (options.Preview && options.Smoke)
        {
            // 无交互桌面还会限制窗口的最大跟踪尺寸，先锁定设计尺寸，再由回归用例主动缩放。
            var compact = new Size(MinWidth, MinHeight);
            MinWidth = Width;
            MinHeight = Height;
            Loaded += async (_, _) => await PreviewChecks.RunAsync(this, Model, options.Arguments, compact);
        }
        else
        {
            var area = SystemParameters.WorkArea;
            MinWidth = Math.Min(MinWidth, area.Width);
            MinHeight = Math.Min(MinHeight, area.Height);
            Width = Math.Min(Width, area.Width);
            Height = Math.Min(Height, area.Height);
        }
        AddHandler(DialogHost.DialogOpenedEvent, new DialogOpenedEventHandler(OnMessageOpened));
        AddHandler(DialogHost.DialogClosedEvent, new DialogClosedEventHandler((_, _) => messageOpen = false));
        using var stream = typeof(App).Assembly.GetManifestResourceStream("Snet.Deploy.icon.ico")!;
        Icon = BitmapFrame.Create(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);

        // WpfMUI 26.357.1 在 x86 上把旧画刷的无符号句柄转为 IntPtr 时可能溢出。
        // 32 位进程直接应用 Snet 主题和 WPF 合成背景，避免重复设置窗口类画刷。
        if (!Environment.Is64BitProcess)
            SkinCommand = new AsyncRelayCommand(SwitchX86SkinAsync);
        LanguageCommand = new AsyncRelayCommand(() =>
            LanguageHandler.SetLanguageAsync(App.English ? Snet.Model.@enum.LanguageType.zh : Snet.Model.@enum.LanguageType.en));
        displayedEnglish = App.English;
        Snet.Core.handler.LanguageHandler.OnLanguageEventAsync += OnLanguageChangedAsync;
        Closing += OnWindowClosing;
        Closed += (_, _) =>
        {
            Snet.Core.handler.LanguageHandler.OnLanguageEventAsync -= OnLanguageChangedAsync;
            tray?.Dispose();
            tray = null;
            Model.Dispose();
        };
        if (!options.Preview)
            Loaded += RestoreLayout;
    }

    /// <summary>Snet 更新静态资源后刷新动态绑定，保留原工作台及其焦点、会话和任务。</summary>
    /// <param name="sender">语言事件来源。</param>
    /// <param name="result">Snet 语言切换结果。</param>
    /// <returns>本次界面语言同步任务。</returns>
    Task OnLanguageChangedAsync(object? sender, Snet.Model.data.EventLanguageResult result)
    {
        if (!result.Status || Dispatcher.HasShutdownStarted)
            return Task.CompletedTask;
        void RefreshLanguage()
        {
            // WindowBase 初始化对话框时也会发布当前语言，避免重复刷新及打断输入。
            bool english = App.English;
            if (displayedEnglish == english || !IsLoaded)
                return;
            displayedEnglish = english;
            Model.Relocalize();
        }
        if (!Dispatcher.CheckAccess())
            return Dispatcher.InvokeAsync(RefreshLanguage).Task;
        RefreshLanguage();
        return Task.CompletedTask;
    }

    /// <summary>恢复正常尺寸及最大化状态。屏幕变化时将窗口约束在当前工作区内。</summary>
    /// <param name="sender">首次加载的工作台窗口。</param>
    /// <param name="e">窗口加载事件。</param>
    async void RestoreLayout(object sender, RoutedEventArgs e)
    {
        Loaded -= RestoreLayout;
        await Model.WorkspaceReady;
        if (!IsLoaded)
            return;
        var layout = Model.WindowLayout;
        var area = SystemParameters.WorkArea;
        if (layout.Width > 0 && layout.Height > 0)
        {
            Width = Math.Clamp(layout.Width, MinWidth, Math.Max(area.Width, MinWidth));
            Height = Math.Clamp(layout.Height, MinHeight, Math.Max(area.Height, MinHeight));
            Left = area.Left + Math.Max(0, (area.Width - Width) / 2);
            Top = area.Top + Math.Max(0, (area.Height - Height) / 2);
        }
        if (layout.Maximized)
            WindowState = WindowState.Maximized;
        SizeChanged += RememberLayout;
        StateChanged += RememberLayout;
        InitializeTray();
    }

    /// <summary>最大化时保留还原尺寸，不将最小化状态写入下次启动偏好。</summary>
    /// <param name="sender">工作台窗口。</param>
    /// <param name="e">尺寸或窗口状态变化。</param>
    void RememberLayout(object? sender, EventArgs e)
    {
        if (WindowState == WindowState.Minimized || !IsLoaded)
        {
            if (IsLoaded && Model.TraySettings.MinimizeToTray && IsVisible)
                TryHideToTray();
            return;
        }
        if (WindowState == WindowState.Maximized)
            Model.RememberLayout(RestoreBounds.Width, RestoreBounds.Height, true);
        else
            Model.RememberLayout(ActualWidth, ActualHeight, false);
    }

    /// <summary>切换列表后立即退出时异步等待最后一次偏好写入，再走正常关闭检查。</summary>
    /// <param name="sender">请求关闭的工作台。</param>
    /// <param name="e">在偏好写入期间取消本次关闭，避免释放会话时中断保存。</param>
    async void OnWindowClosing(object? sender, CancelEventArgs e)
    {
        if (e.Cancel || sessionEnding || Dispatcher.HasShutdownStarted)
            return;
        if (tray != null && (messageOpen || waitingForViewSave || !exitConfirmed && confirmingExit))
        {
            e.Cancel = true;
            return;
        }
        if (!exitRequested && Model.TraySettings.CloseToTray && TryHideToTray())
        {
            e.Cancel = true;
            return;
        }
        if (!exitConfirmed && tray != null && (Model.TrayBusy || Model.Terminal?.Connected == true))
        {
            e.Cancel = true;
            await ConfirmTrayExitAsync();
            return;
        }
        if (Model.CanClose(out var pendingViewSave))
            return;
        e.Cancel = true;
        if (pendingViewSave == null && exitConfirmed)
        {
            await WaitForTasksAsync();
            return;
        }
        if (pendingViewSave == null || waitingForViewSave)
        {
            if (pendingViewSave == null)
                exitConfirmed = exitRequested = false;
            return;
        }
        waitingForViewSave = true;
        bool saved = await pendingViewSave;
        waitingForViewSave = false;
        if (saved && IsLoaded && !Dispatcher.HasShutdownStarted)
            Close();
        else
            exitConfirmed = exitRequested = false;
    }

    /// <summary>切换 32 位客户端主题，在主题资源更新后同步合成层颜色。</summary>
    /// <returns>主题及窗口背景刷新任务。</returns>
    private async Task SwitchX86SkinAsync()
    {
        SkinHandler.SetSkin(SkinHandler.GetSkin() == SkinType.Dark ? SkinType.Light : SkinType.Dark);
        await Dispatcher.InvokeAsync(() =>
        {
            if (PresentationSource.FromVisual(this) is System.Windows.Interop.HwndSource { CompositionTarget: { } target } &&
                TryFindResource("WindowBackgroundBrush") is SolidColorBrush brush)
                target.BackgroundColor = brush.Color;
        }, System.Windows.Threading.DispatcherPriority.Background);
    }

    /// <summary>限制 Snet 消息正文尺寸，让批量清单可滚动且保留确认和取消按钮。</summary>
    /// <param name="sender">消息宿主。</param>
    /// <param name="e">弹出内容和会话信息。</param>
    void OnMessageOpened(object sender, DialogOpenedEventArgs e)
    {
        messageOpen = true;
        if (Model.InTray)
            RestoreFromTray();
        if (e.Session.Content is Snet.Windows.Controls.message.OKCancel message)
            _ = Dispatcher.InvokeAsync(() => PrepareMessage(message), System.Windows.Threading.DispatcherPriority.ContextIdle);
    }

    /// <summary>在弹出层挂载后刷新按钮命令，并让长清单在正文内滚动。</summary>
    /// <param name="message">需要自适应窗口大小的正文容器。</param>
    void PrepareMessage(FrameworkElement message)
    {
        var pending = new Stack<DependencyObject>();
        pending.Push(message);
        while (pending.TryPop(out var node))
        {
            if (node is TextBox { IsReadOnly: true } body)
            {
                body.MaxWidth = Math.Min(780, ActualWidth * .7);
                body.MaxHeight = Math.Min(460, ActualHeight * .55);
                body.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
                System.Windows.Input.CommandManager.InvalidateRequerySuggested();
                break;
            }
            for (var index = 0; index < VisualTreeHelper.GetChildrenCount(node); index++)
                pending.Push(VisualTreeHelper.GetChild(node, index));
        }
    }
}
