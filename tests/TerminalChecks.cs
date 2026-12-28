using System.Text;
using Snet.Deploy;

/// <summary>离线检查命令台的连接门槛、输出限流、交互和会话隔离，始终不连接 SSH 或启动本地进程。</summary>
internal static class TerminalChecks
{
    /// <summary>在内存流和本地演示模式中运行命令台回归。</summary>
    /// <returns>预览命令与清理验证完成的任务。</returns>
    public static async Task RunAsync()
    {
        var target = new Target { Host = "preview.invalid", Secret = "sample-secret", SudoPassword = "sample-admin" };
        Reject(target with { Approved = true, Pin = "test" });
        Reject(target with { SshVerified = true, Pin = "test" });
        Reject(target with { SshVerified = true, Approved = true });
        Reject(target with { SshVerified = true, Approved = true, Pin = "test", User = "root" });
        var buffer = new TerminalBuffer();
        buffer.Append("a\u001b[3");
        buffer.Append("1m中\u001b[0m\r");
        buffer.Append("\n\u001b]0;hidden\u001b");
        buffer.Append("\\b\u001b]52;hidden\ac\b!\n20%\r100%");
        Require(buffer.ReadChanges() == "a中\nb!\n100%" && buffer.ReadChanges() == null, "ANSI, OSC, CRLF, progress and backspace");
        buffer.Clear();
        var payload = new string('x', 4095) + "中文😀$ ";
        using var source = new MemoryStream(Encoding.UTF8.GetBytes(payload));
        TerminalSession.Read(source, buffer, CancellationToken.None);
        Require(buffer.ReadChanges() == payload, "split UTF-8 and prompt without newline");
        buffer.Append(new string('1', 120000) + "tail");
        Require(buffer.ReadChanges() is { Length: 32768 } output && output.EndsWith("tail", StringComparison.Ordinal), "bounded output");
        buffer.Clear();
        source.Position = 0;
        TerminalSession.Read(source, buffer, new CancellationToken(true));
        Require(source.Position == 0 && buffer.ReadChanges() == null, "cancelled reader");
        Require(TerminalViewModel.IsPasswordPrompt("[sudo] password for deploy: ") &&
            TerminalViewModel.IsPasswordPrompt("deploy 的密码：") &&
            !TerminalViewModel.IsPasswordPrompt("Password:\nuser@host:$ "), "interactive credential prompts");

        int lost = 0;
        using var terminal = new TerminalViewModel(target, true, new DesktopDialogs(), () => lost++);
        await terminal.StartAsync();
        Require(terminal.Connected && terminal.Output.Contains("pwd"), "offline terminal");
        terminal.Input = "pwd";
        await terminal.SendCommand.ExecuteAsync(null);
        Require(terminal.Output.Contains("/home/deploy") && terminal.Input == "", "preview working directory");
        terminal.Input = "echo $(pwd)";
        await terminal.SendCommand.ExecuteAsync(null);
        Require(terminal.Output.Contains("echo $(pwd)\n$(pwd)"), "literal echo only");
        terminal.Input = "draft";
        terminal.PreviousCommand.Execute(null);
        Require(terminal.Input == "echo $(pwd)", "previous command");
        terminal.NextCommand.Execute(null);
        Require(terminal.Input == "draft", "restore draft");
        string before = terminal.Output;
        foreach (string input in new[] { target.Secret, target.SudoPassword, "pwd\necho demo", "demo\u0003", new string('x', 4097) })
        {
            terminal.Input = input;
            await terminal.SendCommand.ExecuteAsync(null);
            Require(terminal.Output == before, "deny credential, control or oversize input");
        }
        terminal.Input = "demo";
        await terminal.InterruptCommand.ExecuteAsync(null);
        Require(terminal.Output.EndsWith("^C\n$ ", StringComparison.Ordinal) && terminal.Input == "", "interrupt discards draft");
        terminal.ClearCommand.Execute(null);
        Require(terminal.Output.Length == 0, "clear");
        await terminal.ReconnectCommand.ExecuteAsync(null);
        terminal.PreviousCommand.Execute(null);
        Require(terminal.Input == "" && !terminal.Output.Contains("$(pwd)"), "no replay on reconnect");
        terminal.Dispose();
        await terminal.StartAsync();
        Require(!terminal.Connected && !terminal.SendCommand.CanExecute(null) && terminal.Output == "" && lost == 0, "terminal disposal");
        Console.WriteLine("OK terminal trust, bounded stream, ANSI, offline input, history and disposal");
    }

    /// <summary>验证构造阶段已拒绝不可信目标，不发起任何连接。</summary>
    /// <param name="target">缺失一项信任条件的模拟服务器。</param>
    private static void Reject(Target target)
    {
        try { using var session = new TerminalSession(target); }
        catch (Exception ex) when (ex is InvalidOperationException or InvalidDataException) { return; }
        throw new InvalidOperationException("Unverified terminal target accepted");
    }

    /// <summary>通过场景名称定位失败，不打印输入或输出正文。</summary>
    /// <param name="condition">检查结果。</param>
    /// <param name="scenario">离线场景名。</param>
    private static void Require(bool condition, string scenario)
    {
        if (!condition) throw new InvalidOperationException("Terminal: " + scenario);
    }
}
