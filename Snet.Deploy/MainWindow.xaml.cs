using MaterialDesignThemes.Wpf;
using Snet.Windows.Core.handler;
using Snet.Windows.Core.@enum;
using System.Windows.Media.Imaging;
using System.Windows.Controls;
using System.Windows.Media;

namespace Snet.Deploy;

/// <summary>工作台宿主，仅处理 WpfMUI 生命周期、主题和语言。</summary>
public partial class MainWindow : WindowBase
{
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
        using var stream = typeof(App).Assembly.GetManifestResourceStream("Snet.Deploy.icon.ico")!;
        Icon = BitmapFrame.Create(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);

        // WpfMUI 26.357.1 在 x86 上把旧画刷的无符号句柄转为 IntPtr 时可能溢出。
        // 32 位进程直接应用 Snet 主题和 WPF 合成背景，避免重复设置窗口类画刷。
        if (!Environment.Is64BitProcess)
            SkinCommand = new AsyncRelayCommand(SwitchX86SkinAsync);
        LanguageCommand = new AsyncRelayCommand(async () =>
        {
            await LanguageHandler.SetLanguageAsync(English ? Snet.Model.@enum.LanguageType.zh : Snet.Model.@enum.LanguageType.en);
            Content = new Workbench();
            Model.Relocalize();
        });
        Closing += (_, e) => e.Cancel = !Model.CanClose();
        Closed += (_, _) => Model.Dispose();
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
