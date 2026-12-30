using System.Windows.Media;

namespace Snet.Deploy;

/// <summary>在真实的 Snet 编辑器排版结果中验证命令台样式与纯文本选择。</summary>
internal static class TerminalColorChecks
{
    /// <summary>检查流式颜色、相同内容变色和追加时的选择保留，并恢复原始画面。</summary>
    /// <param name="window">离线演示窗口。</param>
    /// <param name="panel">已显示的命令台。</param>
    /// <param name="shell">本地模拟会话。</param>
    /// <param name="small">是否为最小尺寸检查。</param>
    /// <returns>实际排版与截图完成的任务。</returns>
    internal static async Task RunAsync(MainWindow window, TerminalPanel panel, TerminalViewModel shell, bool small)
    {
        var saved = shell.Frame;
        var editor = panel.TerminalOutput;
        var sample = new TerminalBuffer();
        sample.Append("\u001b[1;32mdeploy@ubuntu\u001b[0m:\u001b[1;34m~/services\u001b[0m$ demo\n");
        sample.Append("\u001b[38;5;214mWARN\u001b[0m  \u001b[4;38;2;55;161;226mSnet.Deploy\u001b[0m\n");
        sample.Append("\u001b[48;2;24;100;77;97m OK \u001b[m  Ubuntu\n");
        sample.Append("\u001b[31mERROR\u001b[0m  demo");
        var text = sample.ReadChanges(out int lines, out var spans)!;
        try
        {
            shell.ApplyOutput(text, lines, spans);
            await Task.Delay(60);
            window.UpdateLayout();
            var view = editor.TextArea.TextView;
            var runs = view.VisualLines.SelectMany(line => line.Elements).Select(element => element.TextRunProperties).ToList();
            if (!editor.IsReadOnly || editor.CanUndo || editor.Text != text || editor.Options.EnableHyperlinks ||
                !runs.Any(run => run.Typeface.Weight == FontWeights.Bold) ||
                !runs.Any(run => run.ForegroundBrush is SolidColorBrush { Color: { R: 255, G: 175, B: 0 } }) ||
                !runs.Any(run => run.ForegroundBrush is SolidColorBrush { Color: { R: 55, G: 161, B: 226 } } &&
                                 run.TextDecorations?.Count > 0) ||
                !runs.Any(run => run.BackgroundBrush is SolidColorBrush { Color: { R: 24, G: 100, B: 77 } }))
                throw new InvalidOperationException("Terminal SGR colors, font, read-only text or link isolation");
            PreviewChecks.Capture(window, small ? "terminal-color-small.png" : "terminal-color.png");
            editor.Select(0, 13);
            sample.Append("\n$ ");
            shell.ApplyOutput(sample.ReadChanges(out int added, out var next)!, added, next);
            if (editor.SelectedText != "deploy@ubuntu" || editor.CanUndo)
                throw new InvalidOperationException("Terminal selection lost on append");
            shell.ApplyOutput(shell.Output);
            window.UpdateLayout();
            if (view.VisualLines.SelectMany(line => line.Elements).Any(element =>
                element.TextRunProperties.ForegroundBrush is SolidColorBrush { Color: { R: 255, G: 175, B: 0 } }))
                throw new InvalidOperationException("Stale terminal color after same-text reset");
        }
        finally
        {
            editor.Select(0, 0);
            shell.ApplyOutput(saved.Text, spans: saved.Spans);
        }
    }
}
