namespace Snet.Deploy;

/// <summary>按字符保留最近的终端输出，在读线程消化跨包的控制序列，按需为界面生成快照。</summary>
internal sealed class TerminalBuffer
{
    private const int Capacity = 32768;
    private const int Escape = 1, Sequence = 2, ControlString = 3, StringEscape = 4, Charset = 5;
    private readonly char[] ring = new char[Capacity];
    private int start, count, lineLength, state, unreadLines;
    private bool carriageReturn, changed;

    /// <summary>接受解码后的文本，过滤 ANSI 颜色、窗口标题、剪贴板和不可见控制字符。</summary>
    /// <param name="text">本次接收的完整字符片段。</param>
    internal void Append(ReadOnlySpan<char> text)
    {
        lock (ring)
        {
            foreach (var value in text)
            {
                if (ConsumeControl(value)) continue;
                if (value == '\r')
                {
                    carriageReturn = true;
                    continue;
                }
                if (value == '\b')
                {
                    if (lineLength > 0)
                    {
                        count--;
                        lineLength--;
                        changed = true;
                    }
                    continue;
                }
                if (char.IsControl(value) && value is not ('\n' or '\t')) continue;
                if (carriageReturn && value != '\n')
                {
                    count -= lineLength;
                    lineLength = 0;
                }
                carriageReturn = false;
                if (count == Capacity)
                {
                    start = (start + 1) % Capacity;
                    count--;
                }
                ring[(start + count++) % Capacity] = value;
                if (value == '\n' && unreadLines < Capacity) unreadLines++;
                lineLength = value == '\n' ? 0 : Math.Min(lineLength + 1, count);
                changed = true;
            }
        }
    }

    /// <summary>处理 ESC、CSI、OSC、DCS 等不同长度的终端控制序列，不缓存控制序列载荷。</summary>
    /// <param name="value">本次待判断的字符。</param>
    /// <returns>字符已作为控制序列消费时返回真。</returns>
    private bool ConsumeControl(char value)
    {
        if (state is ControlString or StringEscape)
        {
            state = value is '\a' or '\u009c' || state == StringEscape && value == '\\'
                ? 0 : value == '\u001b' ? StringEscape : ControlString;
            return true;
        }
        if (value == '\u001b') state = Escape;
        else if (value == '\u009b') state = Sequence;
        else if (value is '\u0090' or '\u009d' or '\u009e' or '\u009f') state = ControlString;
        else if (state == Escape)
            state = value switch
            {
                '[' => Sequence,
                ']' or 'P' or '^' or '_' or 'X' => ControlString,
                >= ' ' and <= '/' => Charset,
                _ => 0
            };
        else if (state == Sequence)
        {
            if (value is >= '@' and <= '~') state = 0;
        }
        else if (state == Charset) state = 0;
        else return false;
        return true;
    }

    /// <summary>按时间顺序复制环形缓存，空闲期间不分配字符串。</summary>
    /// <returns>自上次读取后有变化的完整文本，未变化时返回空引用。</returns>
    internal string? ReadChanges() => ReadChanges(out _);

    /// <summary>同一次锁内取出快照和新增完整行数，避免重复识别历史提示。</summary>
    /// <param name="completedLines">自上次读取后新增的换行数，最多为缓存容量。</param>
    /// <returns>变化后的完整快照，空闲时为空引用。</returns>
    internal string? ReadChanges(out int completedLines)
    {
        lock (ring)
        {
            completedLines = unreadLines;
            unreadLines = 0;
            if (!changed) return null;
            changed = false;
            if (count > 0 && char.IsLowSurrogate(ring[start]))
            {
                count--;
                start = (start + 1) % Capacity;
                lineLength = Math.Min(lineLength, count);
            }
            return string.Create(count, this, static (destination, source) =>
            {
                int tail = Math.Min(source.count, Capacity - source.start);
                source.ring.AsSpan(source.start, tail).CopyTo(destination);
                source.ring.AsSpan(0, source.count - tail).CopyTo(destination[tail..]);
            });
        }
    }

    /// <summary>立即丢弃已显示和待显示的内容，保留跨包的 ANSI 解析状态。</summary>
    internal void Clear()
    {
        lock (ring)
        {
            Array.Clear(ring);
            start = count = lineLength = unreadLines = 0;
            carriageReturn = false;
            changed = false;
        }
    }
}
