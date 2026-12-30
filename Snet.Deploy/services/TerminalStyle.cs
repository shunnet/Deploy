namespace Snet.Deploy;

/// <summary>终端的 SGR 状态。默认值使用主题色，1 至 256 为索引色，真彩色保留独立标记位。</summary>
/// <param name="Foreground">前景色。</param>
/// <param name="Background">背景色。</param>
/// <param name="Bold">加粗。</param>
/// <param name="Underline">下划线。</param>
/// <param name="Inverse">反显。</param>
internal readonly record struct TerminalStyle(int Foreground, int Background, bool Bold, bool Underline, bool Inverse)
{
    internal const int TrueColor = 1 << 24;

    /// <summary>处理一条完整的 SGR 指令。参数长度、数量都有上限，损坏的扩展色不会误触发其他样式。</summary>
    /// <param name="parameters">不含 CSI 前缀和 m 结束符的参数。</param>
    /// <returns>应用指令后的状态，无法解析时保持原样。</returns>
    internal TerminalStyle Apply(ReadOnlySpan<char> parameters)
    {
        Span<int> codes = stackalloc int[32];
        int count = 0;
        while (true)
        {
            if (count == codes.Length) return this;
            int separator = parameters.IndexOfAny(';', ':');
            var part = separator < 0 ? parameters : parameters[..separator];
            int code = 0;
            foreach (char c in part)
            {
                if (!char.IsAsciiDigit(c) || code > 999) return this;
                code = code * 10 + c - '0';
            }
            codes[count++] = code;
            if (separator < 0) break;
            // ISO 8613-6 的 38:2::R:G:B 可省略色彩空间标识。
            if (parameters[separator] == ':' && code == 2 && count >= 2 && codes[count - 2] is 38 or 48 &&
                parameters[separator..].StartsWith("::"))
                separator++;
            parameters = parameters[(separator + 1)..];
        }

        var style = this;
        for (int i = 0; i < count; i++)
        {
            int code = codes[i];
            if (code is 38 or 48 or 58)
            {
                int color;
                if (i + 2 < count && codes[i + 1] == 5 && codes[i + 2] <= 255)
                {
                    color = codes[i + 2] + 1;
                    i += 2;
                }
                else if (i + 4 < count && codes[i + 1] == 2 &&
                         codes[i + 2] <= 255 && codes[i + 3] <= 255 && codes[i + 4] <= 255)
                {
                    color = TrueColor | codes[i + 2] << 16 | codes[i + 3] << 8 | codes[i + 4];
                    i += 4;
                }
                else return this;
                if (code == 38) style = style with { Foreground = color };
                if (code == 48) style = style with { Background = color };
                continue;
            }
            style = code switch
            {
                0 => default,
                1 or 22 => style with { Bold = code == 1 },
                4 or 24 => style with { Underline = code == 4 },
                7 or 27 => style with { Inverse = code == 7 },
                >= 30 and <= 37 => style with { Foreground = code - 30 + 1 },
                >= 90 and <= 97 => style with { Foreground = code - 90 + 9 },
                >= 40 and <= 47 => style with { Background = code - 40 + 1 },
                >= 100 and <= 107 => style with { Background = code - 100 + 9 },
                39 => style with { Foreground = 0 },
                49 => style with { Background = 0 },
                _ => style
            };
        }
        return style;
    }
}
