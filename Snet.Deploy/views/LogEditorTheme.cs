using System.Windows.Controls;
using Snet.Windows.Controls.edit;
using System.Windows.Media;
using Snet.Windows.Core.handler;
using Snet.Windows.Core.data;
using Snet.Windows.Controls.data;
using Snet.Windows.Controls.handler;

namespace Snet.Deploy;

/// <summary>主页与运维结果共用的 Snet 日志高亮，随编辑器加载和卸载管理换肤订阅。</summary>
internal sealed class LogEditorTheme
{
    readonly TextEditorControl editor;
    readonly Action<Color, Color>? paletteChanged;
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

    /// <summary>关联只读编辑器，主题变化时可同步使用相同调色板的图表。</summary>
    /// <param name="editor">由视图持有的 Snet 日志编辑器。</param>
    /// <param name="paletteChanged">可选的蓝色与青色画笔更新回调。</param>
    internal LogEditorTheme(TextEditorControl editor, Action<Color, Color>? paletteChanged = null)
    {
        this.editor = editor;
        this.paletteChanged = paletteChanged;
        editor.Loaded += (_, _) =>
        {
            if (handler != null)
                return;
            handler = new EditHandler(editor, [], color: logBackgrounds.Value);
            SkinHandler.OnSkinEventAsync += RefreshLogAsync;
            ApplyLogTheme();
        };
        editor.Unloaded += (_, _) =>
        {
            SkinHandler.OnSkinEventAsync -= RefreshLogAsync;
            handler?.Dispose();
            handler = null;
        };
    }

    /// <summary>等待 Snet 编辑器完成主题切换后同步背景和高亮。</summary>
    /// <param name="sender">主题事件来源。</param>
    /// <param name="e">当前皮肤通知。</param>
    /// <returns>在调度线程同步日志颜色的任务。</returns>
    Task RefreshLogAsync(object? sender, EventSkinResult e)
    {
        var dispatcher = editor.Dispatcher;
        if (dispatcher.HasShutdownStarted)
            return Task.CompletedTask;
        if (!dispatcher.CheckAccess())
            return dispatcher.InvokeAsync(ApplyLogTheme, System.Windows.Threading.DispatcherPriority.Loaded).Task;

        // Snet 逐个等待换肤回调且不捕获同步上下文。界面线程上直接完成，避免后续编辑器在线程池更新控件。
        ApplyLogTheme();
        return Task.CompletedTask;
    }

    /// <summary>从 Snet 当前主题读取语义色，仅初始化及切换主题时重新构建高亮词表。</summary>
    void ApplyLogTheme()
    {
        if (handler == null)
            return;
        foreach (Control control in new Control[] { editor, editor.TextArea })
        {
            control.SetResourceReference(Control.BackgroundProperty, "WindowBackgroundBrush");
            control.SetResourceReference(Control.ForegroundProperty, "TextFillColorPrimaryBrush");
        }
        var keywords = new List<EditModel>();
        Color Add(string resource, params string[] labels)
        {
            var brush = editor.TryFindResource(resource) as SolidColorBrush ?? (SolidColorBrush)editor.FindResource("TextFillColorPrimaryBrush");
            var ink = AccessibleInk(brush.Color, ((SolidColorBrush)editor.Background).Color);
            foreach (var label in labels)
                keywords.Add(new EditModel { Name = label, Color = ink.ToString() });
            return ink;
        }
        Add("SystemFillColorSuccessBrush", "[ Info ]", "TRUE");
        Add("SystemFillColorCriticalBrush", "[ Error ]", "Exception", "异常", "failed", "失败", "FALSE");
        Add("SystemFillColorCautionBrush", "[ Warn ]");
        var blue = Add("PaletteLightBlueBrush", "[ SSH ]");
        var cyan = Add("PaletteCyanBrush", "[ Build ]", "[ SFTP ]", "[ Install ]");
        Add("SystemFillColorSuccessBrush", "[ Deploy ]");
        paletteChanged?.Invoke(blue, cyan);
        handler.SetKeywords(keywords);
        editor.TextArea.TextView.Redraw();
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
        var text = ((SolidColorBrush)editor.FindResource("TextFillColorPrimaryBrush")).Color;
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
