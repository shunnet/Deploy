namespace Snet.Deploy;

/// <summary>不可变的颜色片段，位置始终相对于同一次读取的纯文本快照。</summary>
/// <param name="Start">包含的起始字符偏移。</param>
/// <param name="End">不包含的结束字符偏移。</param>
/// <param name="Style">这一段字符共享的显示属性。</param>
internal readonly record struct TerminalSpan(int Start, int End, TerminalStyle Style);
