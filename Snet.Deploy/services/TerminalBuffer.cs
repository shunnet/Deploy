namespace Snet.Deploy;

/// <summary>按字符保留最近的终端输出，在读线程消化跨包的控制序列，按需为界面生成快照。</summary>
internal sealed class TerminalBuffer
{
    private const int Capacity = 32768;
    private const int MaxSpans = 2048;
    private const int Escape = 1, Sequence = 2, ControlString = 3, StringEscape = 4, Charset = 5;
    private readonly char[] ring = new char[Capacity];
    private readonly char[] parameters = new char[128];
    private int parameterCount;
    private TerminalStyle style;
    private TerminalStyle[]? styles;
    private TerminalSpan[]? scratch;
    private int start, count, lineLength, state, unreadLines;
    private bool carriageReturn, changed;

    /// <summary>同步写入纯文本和显示样式，过滤窗口标题、剪贴板和不可见控制字符。</summary>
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
                        if (lineLength > 0 && char.IsLowSurrogate(ring[(start + count) % Capacity]) &&
                            char.IsHighSurrogate(ring[(start + count - 1) % Capacity]))
                        {
                            count--;
                            lineLength--;
                        }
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
                int index = (start + count++) % Capacity;
                ring[index] = value;
                if (styles == null && style != default) styles = new TerminalStyle[Capacity];
                if (styles != null) styles[index] = style;
                if (value == '\n' && unreadLines < Capacity) unreadLines++;
                lineLength = value == '\n' ? 0 : Math.Min(lineLength + 1, count);
                changed = true;
            }
        }
    }

    /// <summary>仅解析有界的 CSI 颜色参数，直接跳过 OSC、DCS 等控制字符串的全部载荷。</summary>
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
        else if (value == '\u009b' || state == Escape && value == '[')
        {
            state = Sequence;
            parameterCount = 0;
        }
        else if (value is '\u0090' or '\u0098' or '\u009d' or '\u009e' or '\u009f') state = ControlString;
        else if (state == Escape)
            state = value switch
            {
                ']' or 'P' or '^' or '_' or 'X' => ControlString,
                >= ' ' and <= '/' => Charset,
                _ => 0
            };
        else if (state == Sequence)
        {
            if (value is >= '@' and <= '~')
            {
                if (value == 'm' && parameterCount <= parameters.Length)
                    style = style.Apply(parameters.AsSpan(0, parameterCount));
                state = 0;
            }
            else if (parameterCount < parameters.Length && (char.IsAsciiDigit(value) || value is ';' or ':'))
                parameters[parameterCount++] = value;
            else
                parameterCount = parameters.Length + 1;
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
    internal string? ReadChanges(out int completedLines) => ReadChanges(out completedLines, out _);

    /// <summary>同一把锁内生成文本和对应样式，不让覆盖或清空操作错位。</summary>
    /// <param name="completedLines">新增换行数量。</param>
    /// <param name="spans">相对于当前文本的非默认样式片段。</param>
    /// <returns>纯文本快照，未变化时返回空引用。</returns>
    internal string? ReadChanges(out int completedLines, out TerminalSpan[] spans)
    {
        lock (ring)
        {
            spans = [];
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
            if (styles != null) spans = ReadStyles(styles);
            return string.Create(count, this, static (destination, source) =>
            {
                int tail = Math.Min(source.count, Capacity - source.start);
                source.ring.AsSpan(source.start, tail).CopyTo(destination);
                source.ring.AsSpan(0, source.count - tail).CopyTo(destination[tail..]);
            });
        }
    }

    /// <summary>从最近输出向前合并连续样式。极端逐字换色时，较老的片段仍完整保留为纯文本。</summary>
    /// <param name="source">与字符缓存一一对应的样式环。</param>
    /// <returns>按偏移递增排序的有界片段数组。</returns>
    private TerminalSpan[] ReadStyles(TerminalStyle[] source)
    {
        int first = MaxSpans;
        for (int end = count; end > 0;)
        {
            int offset = end - 1;
            var current = source[(start + offset) % Capacity];
            while (offset > 0 && source[(start + offset - 1) % Capacity] == current) offset--;
            if (current != default)
            {
                scratch ??= new TerminalSpan[MaxSpans];
                scratch[--first] = new TerminalSpan(offset, end, current);
                if (first == 0) break;
            }
            end = offset;
        }
        return first == MaxSpans ? [] : scratch![first..];
    }

    /// <summary>立即丢弃已显示和待显示的内容，保留跨包的 ANSI 解析状态。</summary>
    internal void Clear()
    {
        lock (ring)
        {
            Array.Clear(ring);
            styles = null;
            scratch = null;
            style = default;
            start = count = lineLength = unreadLines = 0;
            carriageReturn = false;
            changed = false;
        }
    }
}
