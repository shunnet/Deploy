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
        OutputBox.TextChanged += (_, _) => OutputBox.ScrollToEnd();
    }

    /// <summary>等待 Snet 编辑器完成主题切换后同步背景和高亮。</summary>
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
            foreach (var label in labels)
                keywords.Add(new EditModel { Name = label, Color = brush.Color.ToString() });
        }
        Add("SystemFillColorSuccessBrush", "[ Info ]", "TRUE");
        Add("SystemFillColorCriticalBrush", "[ Error ]", "Exception", "异常", "failed", "失败", "FALSE");
        Add("SystemFillColorCautionBrush", "[ Warn ]");
        Add("PaletteLightBlueBrush", "[ SSH ]");
        Add("PaletteCyanBrush", "[ Build ]", "[ SFTP ]");
        Add("SystemFillColorSuccessBrush", "[ Deploy ]");
        handler.SetKeywords(keywords);
        OutputBox.TextArea.TextView.Redraw();
    }
}
