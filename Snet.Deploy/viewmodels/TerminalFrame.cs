namespace Snet.Deploy;

/// <summary>一次性发布命令台画面，颜色和对应的字符位置共用同一个版本。</summary>
/// <param name="Text">用于显示、认证提示识别和复制的纯文本。</param>
/// <param name="Spans">需要着色的文本片段。</param>
internal sealed record TerminalFrame(string Text, TerminalSpan[] Spans)
{
    /// <summary>未连接、清屏或已释放会话的空画面。</summary>
    internal static TerminalFrame Empty { get; } = new("", []);
}
