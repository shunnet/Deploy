using System.Text;
using Snet.Deploy;

/// <summary>离线检查命令台的连接门槛、输出限流、交互和会话隔离，始终不连接 SSH 或启动本地进程。</summary>
internal static class TerminalChecks
{
    /// <summary>在内存流和本地演示模式中运行命令台回归。</summary>
    /// <returns>预览命令与清理验证完成的任务。</returns>
    public static async Task RunAsync()
    {
        CheckColors();
        var target = new Target { Host = "preview.invalid", Secret = "sample-secret", SudoPassword = "sample-admin" };
        Reject(target with { Approved = true, Pin = "test" });
        Reject(target with { SshVerified = true, Pin = "test" });
        Reject(target with { SshVerified = true, Approved = true });
        Reject(target with { SshVerified = true, Approved = true, Pin = "test", User = "root" });
        var buffer = new TerminalBuffer();
        await CheckInstallerRetryAsync(target);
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
        await CheckSudoAsync(terminal, target);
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

    /// <summary>逐字符模拟 SSH 分包，覆盖 SGR 的状态、边界、控制字符串过滤和高频环形覆盖。</summary>
    private static void CheckColors()
    {
        var buffer = new TerminalBuffer();
        const string sample = "\u001b[1;4;31;104m中😀\u001b[22;24;7;39;49m!\u001b[27m " +
                              "\u009b38;5;214;48;2;0;127;255mA\u001b[mZ\u001b[38:2::4:5:6mB\u001b[0m";
        for (int i = 0; i < sample.Length; i++) buffer.Append(sample.AsSpan(i, 1));
        string? plain = buffer.ReadChanges(out int lines, out var spans);
        Require(plain == "中😀! AZB" && lines == 0 && spans.Length == 4 &&
                spans[0] == new TerminalSpan(0, 3, new TerminalStyle(2, 13, true, true, false)) &&
                spans[1] == new TerminalSpan(3, 4, new TerminalStyle(0, 0, false, false, true)) &&
                spans[2] == new TerminalSpan(5, 6, new TerminalStyle(215, 0x1007FFF, false, false, false)) &&
                spans[3] == new TerminalSpan(7, 8, new TerminalStyle(0x1040506, 0, false, false, false)), "split SGR attributes");
        Require(buffer.ReadChanges(out _, out var empty) == null && empty.Length == 0, "idle color snapshot");
        buffer.Clear();
        buffer.Append("\u001b]52;c;secret\u001b[34mno\u001b\\\u001bPsecret\u009c\u001b[31m22%\r");
        buffer.Append("\u001b[32m😀\b40%\u001b[0m\u001b]8;;https://example.invalid\u0007!\u001b]8;;\a");
        Require(buffer.ReadChanges(out _, out spans) == "40%!" && spans.Length == 1 &&
                spans[0] == new TerminalSpan(0, 3, new TerminalStyle(3, 0, false, false, false)), "progress and control strings");
        buffer.Clear();
        buffer.Append("\u001b[38;5;999m\u001b[" + new string('1', 130) + "m\u001b[?2004h");
        buffer.Append("\u001b[1;93m[sudo]\u001b[0m password for deploy: ");
        Require(TerminalViewModel.IsPasswordPrompt(buffer.ReadChanges(out _, out spans)!) &&
                spans.Length == 1 && spans[0].Style.Foreground == 12, "colored prompt and malformed CSI");
        buffer.Clear();
        buffer.Append(string.Concat(Enumerable.Repeat("\u001b[31ma\u001b[32mb", 20000)));
        Require(buffer.ReadChanges(out _, out spans) is { Length: 32768 } && spans.Length == 2048 &&
                spans[^1].End == 32768 && spans[^1].Style.Foreground == 3, "bounded SGR storm");
        buffer.Clear();
        buffer.Append("plain");
        Require(buffer.ReadChanges(out _, out spans) == "plain" && spans.Length == 0, "reset stale colors");
    }

    /// <summary>模拟普通安装器的分段权限报错，确保管理员重试不自动发送且不跨终端。</summary>
    /// <param name="target">不访问网络的演示主机。</param>
    /// <returns>各失败与清理场景执行完成的任务。</returns>
    private static async Task CheckInstallerRetryAsync(Target target)
    {
        const string error = "ERROR: You need to run the installer as superuser (root account).";
        const string output = error + "\nuser@ubuntu:/opt/snet/XJ$ ";
        var buffer = new TerminalBuffer();
        buffer.Append(new string('x', 34000) + "\r\n\u001b[31m" + error[..35]);
        Require(!RemoteInstaller.RequiresAdmin(buffer.ReadChanges(), 1), "ignore partial installer message");
        buffer.Append(error[35..] + "\u001b[0m\r\n$ ");
        string? text = buffer.ReadChanges(out int lines);
        Require(lines == 1 && RemoteInstaller.RequiresAdmin(text, lines), "wrapped ANSI installer message");
        Require(!RemoteInstaller.RequiresAdmin(output + "pwd\n$ ", 1) &&
            !RemoteInstaller.RequiresAdmin("echo " + output, 1) &&
            !RemoteInstaller.RequiresAdmin("Permission denied\n$ ", 1), "no retry on historical output, echo or generic errors");
        var entry = new RemoteEntry("Viewer.run", "/opt/snet/XJ/Viewer.run", false, false, 128,
            DateTime.UnixEpoch, "rw-r--r--", "1000:1000") { IsRegularFile = true };
        var plan = RemoteInstaller.Prepare("/opt/snet/XJ", entry);
        using var terminal = new TerminalViewModel(target, true, new DesktopDialogs(), () => { });
        await terminal.StartAsync();
        terminal.ApplyOutput(output, 1);
        Require(!terminal.CanRetryInstall, "arbitrary shell output cannot offer sudo");
        terminal.PrepareInstall(plan);
        await terminal.SendCommand.ExecuteAsync(null);
        terminal.ApplyOutput(output, 1);
        Require(terminal.CanRetryInstall && terminal.Input == "" && terminal.Installer == null, "retry only after manual install");
        terminal.RetryInstallCommand.Execute(null);
        Require(terminal.InstallAsAdmin && !terminal.CanRetryInstall && terminal.Input == plan.AdminCommand &&
            terminal.Output == output, "sudo retry is only a draft");
        await terminal.SendCommand.ExecuteAsync(null);
        terminal.ApplyOutput(output, 1);
        Require(!terminal.CanRetryInstall, "admin failure cannot retry automatically");
        foreach (string action in new[] { "edit", "clear", "reconnect", "interrupt", "prompt", "another command" })
        {
            terminal.PrepareInstall(plan);
            await terminal.SendCommand.ExecuteAsync(null);
            terminal.ApplyOutput(output, 1);
            Require(terminal.CanRetryInstall, "retry available before " + action);
            switch (action)
            {
                case "edit": terminal.Input = "do not overwrite"; break;
                case "clear": terminal.ClearCommand.Execute(null); break;
                case "reconnect": await terminal.ReconnectCommand.ExecuteAsync(null); break;
                case "interrupt": await terminal.InterruptCommand.ExecuteAsync(null); break;
                case "prompt": terminal.ApplyOutput("[sudo] password for deploy: "); break;
                default: await terminal.SendCommand.ExecuteAsync(null); break;
            }
            string existing = terminal.Input;
            terminal.RetryInstallCommand.Execute(null);
            Require(!terminal.CanRetryInstall && terminal.Installer == null && terminal.Input == existing, "retry cancelled on " + action);
            await terminal.ReconnectCommand.ExecuteAsync(null);
        }
        Console.WriteLine("OK installer admin retry, split output, explicit send and cleanup");
    }

    /// <summary>以模拟终端快照检查 sudo 提示、单次应答、非 sudo 拦截与历史隔离。</summary>
    /// <param name="terminal">已经输入普通命令的离线命令台。</param>
    /// <param name="target">仅含合成凭据的模拟服务器。</param>
    /// <returns>所有模拟交互完成时结束的任务。</returns>
    private static async Task CheckSudoAsync(TerminalViewModel terminal, Target target)
    {
        const string prompt = "$ sudo bash install.sh\n[sudo: authenticate] 密码： ";
        terminal.ApplyOutput(prompt);
        Require(terminal.SudoPrompt && !terminal.CanEnterCommand && terminal.Input == "" &&
            !terminal.SendCommand.CanExecute(null) && !terminal.PreviousCommand.CanExecute(null), "sudo separates input and history");
        terminal.PreviousCommand.Execute(null);
        Require(terminal.Input == "", "cannot navigate in password field");
        foreach (var invalid in new[] { "", "two\nlines", "abc\u0003", new string('x', 4097) })
        {
            await terminal.SubmitPasswordAsync(invalid);
            Require(terminal.SudoPrompt && terminal.Output == prompt, "reject invalid password input");
        }
        await terminal.SubmitPasswordAsync(target.SudoPassword);
        Require(terminal.CanEnterCommand && !terminal.SudoPrompt && !terminal.Output.Contains(target.SudoPassword), "no local password echo");
        string after = terminal.Output;
        await terminal.SubmitPasswordAsync(target.SudoPassword);
        Require(terminal.Output == after, "stale password submission");
        terminal.PreviousCommand.Execute(null);
        Require(terminal.Input == "echo $(pwd)", "no password in command history");
        terminal.NextCommand.Execute(null);
        Require(terminal.Input == "", "no password or stale draft");
        terminal.ApplyOutput("Sorry, try again.\n[sudo] password for deploy: ");
        Require(terminal.SudoPrompt, "english retry");
        terminal.ApplyOutput("sudo: timed out\n$ ");
        await terminal.SubmitPasswordAsync(target.Secret);
        Require(terminal.CanEnterCommand && terminal.Output.EndsWith("$ "), "timeout never routes password into shell");
        terminal.ApplyOutput("Password: ");
        Require(!terminal.SudoPrompt && !terminal.CanEnterCommand, "unrelated password prompt stays blocked");
        await terminal.InterruptCommand.ExecuteAsync(null);
        Require(terminal.CanEnterCommand, "interrupt unblocks command entry");
        terminal.ApplyOutput("[sudo] deploy 的密码：");
        Require(terminal.SudoPrompt, "localized retry");
        await terminal.InterruptCommand.ExecuteAsync(null);
        Require(!terminal.SudoPrompt && terminal.CanEnterCommand && terminal.Input == "", "cancel sudo prompt");
        Console.WriteLine("OK sudo prompts, explicit submission, retry, timeout, cancellation and history isolation");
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
