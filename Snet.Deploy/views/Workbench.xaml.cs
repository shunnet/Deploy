using System.Windows.Controls;
using System.Windows.Media;
using Snet.Windows.Core.handler;
using Snet.Windows.Core.data;
using Snet.Windows.Controls.data;
using Snet.Windows.Controls.handler;

namespace Snet.Deploy;

/// <summary>工作台按 Daq 控制台方式管理编辑器、主题和高亮资源。</summary>
public partial class Workbench : System.Windows.Controls.UserControl
{
    EditHandler? handler;

    // 编辑器可能在工作台之后收到切换通知，保证两次设置都使用同一模板色。
    static readonly Lazy<(string Dark, string Light)> logBackgrounds = new(() => (ReadBackground("Dark"), ReadBackground("Light")));

    /// <summary>从 Snet 内置模板读取编辑器初始化和换肤使用的背景色。</summary>
    /// <param name="theme">Snet 主题字典名称。</param>
    /// <returns>编辑器背景颜色字符串。</returns>
    static string ReadBackground(string theme)
    {
        var resources = new ResourceDictionary
        {
            Source = new Uri($"pack://application:,,,/Snet.Windows.Core;component/themes/style/{theme}.xaml")
        };
        return ((SolidColorBrush)resources["WindowBackgroundBrush"]).Color.ToString();
    }

    /// <summary>按窗口生命周期订阅主题变化，日志追加时滚至末行。</summary>
    public Workbench()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            if (handler != null)
                return;
            handler = new EditHandler(OutputBox, [], color: logBackgrounds.Value);
            SkinHandler.OnSkinEventAsync += RefreshLogAsync;
            ApplyLogTheme();
            OutputBox.ScrollToEnd();
        };
        Unloaded += (_, _) =>
        {
            SkinHandler.OnSkinEventAsync -= RefreshLogAsync;
            handler?.Dispose();
            handler = null;
        };
        OutputBox.TextChanged += (_, _) =>
        {
            if (DataContext is MainWindowModel { Follow: true })
                OutputBox.ScrollToEnd();
        };
    }

    /// <summary>等待 Snet 编辑器完成主题切换后同步背景和高亮。</summary>
    /// <param name="sender">主题事件来源。</param>
    /// <param name="e">当前皮肤通知。</param>
    /// <returns>在调度线程同步日志颜色的任务。</returns>
    Task RefreshLogAsync(object? sender, EventSkinResult e) => Dispatcher.InvokeAsync(ApplyLogTheme, System.Windows.Threading.DispatcherPriority.Loaded).Task;

    /// <summary>从 Snet 当前主题读取语义色，仅初始化及切换主题时重新构建高亮词表。</summary>
    void ApplyLogTheme()
    {
        if (handler == null)
            return;
        foreach (Control control in new Control[] { OutputBox, OutputBox.TextArea })
        {
            control.SetResourceReference(Control.BackgroundProperty, "WindowBackgroundBrush");
            control.SetResourceReference(Control.ForegroundProperty, "TextFillColorPrimaryBrush");
        }
        var keywords = new List<EditModel>();
        void Add(string resource, params string[] labels)
        {
            var brush = TryFindResource(resource) as SolidColorBrush ?? (SolidColorBrush)FindResource("TextFillColorPrimaryBrush");
            var ink = AccessibleInk(brush.Color, ((SolidColorBrush)OutputBox.Background).Color);
            if (resource is "PaletteLightBlueBrush" or "PaletteCyanBrush")
            {
                var stroke = new SolidColorBrush(ink);
                stroke.Freeze();
                Resources[resource == "PaletteLightBlueBrush" ? "MonitorCpuBrush" : "MonitorRamBrush"] = stroke;
            }
            foreach (var label in labels)
                keywords.Add(new EditModel { Name = label, Color = ink.ToString() });
        }
        Add("SystemFillColorSuccessBrush", "[ Info ]", "TRUE");
        Add("SystemFillColorCriticalBrush", "[ Error ]", "Exception", "异常", "failed", "失败", "FALSE");
        Add("SystemFillColorCautionBrush", "[ Warn ]");
        Add("PaletteLightBlueBrush", "[ SSH ]");
        Add("PaletteCyanBrush", "[ Build ]", "[ SFTP ]", "[ Install ]");
        Add("SystemFillColorSuccessBrush", "[ Deploy ]");
        handler.SetKeywords(keywords);
        OutputBox.TextArea.TextView.Redraw();
    }

    /// <summary>按 sRGB 相对亮度求两个模板颜色的对比度。</summary>
    /// <param name="a">前景颜色。</param>
    /// <param name="b">背景颜色。</param>
    /// <returns>较亮与较暗颜色的相对亮度比。</returns>
    internal static double Contrast(Color a, Color b)
    {
        static double Luminance(Color c) => .2126 * c.ScR + .7152 * c.ScG + .0722 * c.ScB;
        var first = Luminance(a);
        var second = Luminance(b);
        return (Math.Max(first, second) + .05) / (Math.Min(first, second) + .05);
    }

    /// <summary>保留 Snet 语义色相，必要时向主题文字色靠拢，确保小字号日志可读。</summary>
    /// <param name="color">Snet 调色板原色。</param>
    /// <param name="background">编辑器实际背景。</param>
    /// <returns>可用于文字和折线的颜色。</returns>
    internal Color AccessibleInk(Color color, Color background)
    {
        var text = ((SolidColorBrush)FindResource("TextFillColorPrimaryBrush")).Color;
        for (int i = 0; i <= 32; i++)
        {
            byte Mix(byte from, byte to) => (byte)((from * (32 - i) + to * i) / 32);
            var candidate = Color.FromRgb(Mix(color.R, text.R), Mix(color.G, text.G), Mix(color.B, text.B));
            if (Contrast(candidate, background) >= 4.5)
                return candidate;
        }
        return text;
    }
}
