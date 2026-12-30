using System.Windows.Media;
using Snet.Windows.Controls.edit;
using Snet.Windows.Controls.edit.Document;
using Snet.Windows.Controls.edit.Rendering;

namespace Snet.Deploy;

/// <summary>仅在 Snet 编辑器排版可见行时应用 ANSI 样式，文档始终只存纯文本。</summary>
internal sealed class TerminalColorizer : DocumentColorizingTransformer
{
    private readonly TextEditorControl editor;
    private readonly Dictionary<int, SolidColorBrush> brushes = [];
    private TerminalFrame frame = TerminalFrame.Empty;

    /// <summary>将终端作为只读输出视图，关闭外部链接、拖放与撤销记录。</summary>
    /// <param name="editor">命令台使用的 Snet 文本编辑器。</param>
    internal TerminalColorizer(TextEditorControl editor)
    {
        this.editor = editor;
        editor.Options.EnableHyperlinks = false;
        editor.Options.EnableEmailHyperlinks = false;
        editor.Options.EnableTextDragDrop = false;
        editor.Document.UndoStack.SizeLimit = 0;
        editor.TextArea.Background = Brushes.Transparent;
        editor.TextArea.SetResourceReference(System.Windows.Controls.Control.ForegroundProperty, "TextFillColorPrimaryBrush");
        editor.TextArea.TextView.LineTransformers.Add(this);
    }

    /// <summary>常规输出只追加增量，覆盖进度行时只替换变化的尾段。纯样式更新也刷新可见区域。</summary>
    /// <param name="next">来自当前会话的新画面。</param>
    internal void Display(TerminalFrame next)
    {
        var previous = frame;
        if (ReferenceEquals(previous, next)) return;
        frame = next;
        int prefix = previous.Text.AsSpan().CommonPrefixLength(next.Text);
        if (prefix < previous.Text.Length || prefix < next.Text.Length)
        {
            int selection = editor.SelectionStart;
            int length = editor.SelectionLength;
            editor.Document.Replace(prefix, previous.Text.Length - prefix, next.Text[prefix..]);
            if (length != 0 && selection + length <= prefix)
                editor.Select(selection, length);
            else if (length != 0)
                editor.Select(0, 0);
        }
        if (prefix == 0) return;
        // 追加的着色片段由文档增量排版处理，只有已有文本的颜色变化才需重绘。
        int shared = Math.Min(previous.Spans.Length, next.Spans.Length);
        if (!previous.Spans.AsSpan(0, shared).SequenceEqual(next.Spans.AsSpan(0, shared)) ||
            previous.Spans.Length > shared && previous.Spans[shared].Start < prefix ||
            next.Spans.Length > shared && next.Spans[shared].Start < prefix)
            editor.TextArea.TextView.Redraw();
    }

    /// <summary>按字符偏移二分定位首个相交片段，忽略行分隔符与默认样式。</summary>
    /// <param name="line">编辑器请求排版的逻辑行。</param>
    protected override void ColorizeLine(DocumentLine line)
    {
        var spans = frame.Spans;
        if (spans.Length == 0 || line.Length == 0) return;
        int left = 0, right = spans.Length;
        while (left < right)
        {
            int middle = (left + right) / 2;
            if (spans[middle].End <= line.Offset) left = middle + 1;
            else right = middle;
        }
        // 单行逐字换色时限制编辑器的视觉元素拆分成本。
        int limit = Math.Min(left + 256, spans.Length);
        for (int i = left; i < limit && spans[i].Start < line.EndOffset; i++)
        {
            var span = spans[i];
            ChangeLinePart(Math.Max(span.Start, line.Offset), Math.Min(span.End, line.EndOffset),
                element => ApplyStyle(element.TextRunProperties, span.Style));
        }
    }

    /// <summary>使用不可变画笔设置色彩与字形。反显只交换当前片段的前景和背景。</summary>
    /// <param name="properties">当前文本片段的排版属性。</param>
    /// <param name="style">SSH 数据流解析出的样式。</param>
    private void ApplyStyle(VisualLineElementTextRunProperties properties, TerminalStyle style)
    {
        var foreground = style.Foreground == 0 ? editor.Foreground : ResolveBrush(style.Foreground);
        Brush? background = style.Background == 0 ? null : ResolveBrush(style.Background);
        if (style.Inverse)
            (foreground, background) = (background ?? (Brush)editor.FindResource("WindowBackgroundBrush"), foreground);
        properties.SetForegroundBrush(foreground);
        if (background != null) properties.SetBackgroundBrush(background);
        if (style.Bold)
        {
            var font = properties.Typeface;
            properties.SetTypeface(new Typeface(font.FontFamily, font.Style, FontWeights.Bold, font.Stretch));
        }
        if (style.Underline) properties.SetTextDecorations(TextDecorations.Underline);
    }

    /// <summary>解析 xterm 调色板或直接使用 24 位真彩色，限制不重复颜色的画笔缓存。</summary>
    /// <param name="code">非默认颜色编码。</param>
    /// <returns>可共享的冻结画笔。</returns>
    private SolidColorBrush ResolveBrush(int code)
    {
        int rgb = code >= TerminalStyle.TrueColor ? code & 0xFFFFFF : Palette(code - 1);
        if (brushes.TryGetValue(rgb, out var brush)) return brush;
        brush = new SolidColorBrush(Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb));
        brush.Freeze();
        if (brushes.Count == 512) brushes.Clear();
        brushes.Add(rgb, brush);
        return brush;
    }

    /// <summary>基础 16 色随 Snet 亮暗主题调整，后续 216 个立方体颜色和 24 个灰阶遵循 xterm 色表。</summary>
    /// <param name="index">从零开始的索引。</param>
    /// <returns>不含透明通道的 RGB 数值。</returns>
    private int Palette(int index)
    {
        if (index < 16)
        {
            ReadOnlySpan<int> dark = [0x101010, 0xFF8181, 0x84D984, 0xF6D365, 0x84B9FF, 0xDF9AF6, 0x66DBDF, 0xE8E8E8,
                                      0xB0B0B0, 0xFFA5A5, 0xACF6AC, 0xFFEB8D, 0xAECFFF, 0xF0B7FF, 0x9DEEF2, 0xFFFFFF];
            ReadOnlySpan<int> light = [0x101010, 0xA01520, 0x176830, 0x825000, 0x124DA5, 0x872092, 0x005C66, 0x666666,
                                       0x606060, 0xC01829, 0x00813C, 0x946300, 0x1467CE, 0xB02AA5, 0x007884, 0xFFFFFF];
            return editor.Foreground is SolidColorBrush { Color.R: >= 128 } ? dark[index] : light[index];
        }
        if (index >= 232) return (8 + (index - 232) * 10) * 0x010101;
        static int Channel(int value) => value == 0 ? 0 : 55 + 40 * value;
        int cube = index - 16;
        return Channel(cube / 36) << 16 | Channel(cube / 6 % 6) << 8 | Channel(cube % 6);
    }
}
