namespace Snet.Deploy;

/// <summary>命令台跟随服务器会话，切换部署包时保留终端输出和输入历史，不写入工作区与运行日志。</summary>
internal sealed class TerminalViewModel : BindNotify, IDisposable
{
    private const string PreviewPrompt = "\n\u001b[1;32m$ \u001b[0m";
    private readonly bool preview;
    private readonly IDesktopDialogs dialogs;
    private readonly Action disconnected;
    private readonly List<string> history = [];
    private TerminalSession? session;
    private TerminalBuffer buffer = new();
    private string draft = "";
    private int cursor;
    private bool disposed;
    private TerminalInputMode mode;
    private RemoteInstaller? pendingInstall;
    private bool installWritten;
    private bool adminRequired;
    private QuickCommand? stagedCommand;
    private string stagedLine = "";

    /// <summary>服务管理命令回到工作台原有的单机操作队列。</summary>
    internal Func<Target, QuickCommand, Task>? RunServiceAsync { get; init; }

    /// <summary>同一主机切包后取消基于旧部署目录的命令变量读取。</summary>
    internal Action? PackageChanged { get; init; }

    /// <summary>区分同一终端重新登录前后的异步请求。</summary>
    internal int Generation { get; private set; }

    /// <summary>绑定当前服务器和窗口服务，等待工作台进入命令台再建立通道。</summary>
    /// <param name="target">工作台选中的服务器。</param>
    /// <param name="preview">离线演示仅对预定义输入产生模拟文本。</param>
    /// <param name="dialogs">仅提供显式复制所需的剪贴板服务。</param>
    /// <param name="disconnected">SSH 登录失败或传输已断开时通知工作台。</param>
    public TerminalViewModel(Target target, bool preview, IDesktopDialogs dialogs, Action disconnected)
    {
        Server = target;
        this.preview = preview;
        this.dialogs = dialogs;
        this.disconnected = disconnected;
        SendCommand = new AsyncRelayCommand(() => SendAsync(false), () => CanEnterCommand);
        InterruptCommand = new AsyncRelayCommand(() => SendAsync(true), () => Connected);
        ClearCommand = new RelayCommand(Clear);
        CopyCommand = new AsyncRelayCommand(CopyAsync);
        ReconnectCommand = new AsyncRelayCommand(StartAsync, () => !disposed && (session == null || Connected));
        PreviousCommand = new RelayCommand(() => Navigate(-1), () => CanEnterCommand);
        NextCommand = new RelayCommand(() => Navigate(1), () => CanEnterCommand);
        RetryInstallCommand = new RelayCommand(PrepareAdminRetry);
    }

    /// <summary>命令台所属的当前服务器记录，用于验证输入和处理断线通知。</summary>
    internal Target Server { get; private set; }

    /// <summary>仅在同一条服务器记录的 SSH 身份及凭据保持不变时复用交互通道。</summary>
    /// <param name="next">切换部署包或刷新配置后工作台选中的目标。</param>
    /// <returns>可继续使用当前会话时返回真，失败时保留原绑定供工作台释放。</returns>
    internal bool TryRebind(Target next)
    {
        if (disposed || !Server.SshVerified || !next.SshVerified || Server.SessionId != next.SessionId ||
            !Server.SameHost(next) || Server.User != next.User || Server.Approved != next.Approved ||
            Server.Pin != next.Pin || Server.Key != next.Key || Server.Secret != next.Secret ||
            Server.SudoPassword != next.SudoPassword)
            return false;
        if (!ReferenceEquals(Server, next))
        {
            PackageChanged?.Invoke();
            if (stagedCommand != null && Input == stagedLine) Input = "";
        }
        Server = next;
        return true;
    }

    /// <summary>只允许快捷命令替换尚未修改的快捷命令草稿，不干扰安装或人工输入。</summary>
    /// <param name="command">尚未执行的目录项。</param>
    /// <param name="line">按当前主机和包展开的单行文本。</param>
    /// <returns>填入成功后才允许处理双击。</returns>
    internal bool StageQuickCommand(QuickCommand command, string line)
    {
        Render();
        if (disposed || !CanEnterCommand || SendCommand.IsRunning || Installer != null || pendingInstall != null ||
            Input.Length != 0 && (stagedCommand == null || Input != stagedLine) || !QuickTemplate.ValidText(line, 4096) ||
            ContainsCredential(line, Server.Secret) || ContainsCredential(line, Server.SudoPassword))
            return false;
        Input = line;
        stagedCommand = command;
        stagedLine = line;
        return true;
    }

    /// <summary>尚未发送的单行输入。</summary>
    public string Input
    {
        get => GetProperty(() => Input) ?? "";
        set
        {
            if (string.IsNullOrEmpty(value))
            {
                stagedCommand = null;
                stagedLine = "";
            }
            if (!string.IsNullOrEmpty(value)) ResetInstallRetry();
            if (Installer != null && value != (InstallAsAdmin ? Installer.AdminCommand : Installer.Command))
            {
                Installer = null;
                OnPropertyChanged(nameof(Installer));
                OnPropertyChanged(nameof(InstallPreview));
            }
            SetProperty(() => Input, value);
            if (Installer != null) OnPropertyChanged(nameof(InstallPreview));
        }
    }

    /// <summary>仅在命令保持原样时显示来源与安装选项，用户编辑后按普通命令处理。</summary>
    public RemoteInstaller? Installer { get; private set; }

    /// <summary>仅为准备中的安装命令提供换行预览，不展示用户输入的其他内容。</summary>
    public string InstallPreview => Installer == null ? "" : Input;

    /// <summary>用户显式切换安装器权限，仅切换草稿内容，不执行命令。</summary>
    public bool InstallAsAdmin
    {
        get => GetProperty(() => InstallAsAdmin);
        set
        {
            if (value && Installer?.AdminCommand == null) return;
            SetProperty(() => InstallAsAdmin, value);
            if (Installer is { CanElevate: true } plan)
                Input = value ? plan.AdminCommand! : plan.Command;
        }
    }

    /// <summary>在新终端就绪后预填命令，保留显式回车确认和原有的密码输入保护。</summary>
    /// <param name="installer">用户本次选择或确认重新准备的安装计划。</param>
    internal void PrepareInstall(RemoteInstaller installer)
    {
        if (!CanEnterCommand || disposed || Input.Length != 0) return;
        Installer = installer;
        SetProperty(() => InstallAsAdmin, installer.UseAdmin && installer.CanElevate);
        Input = InstallAsAdmin ? installer.AdminCommand! : installer.Command;
        OnPropertyChanged(nameof(Installer));
    }

    /// <summary>仅在当前会话普通安装明确返回管理员权限错误后显示。</summary>
    public bool CanRetryInstall => pendingInstall != null && adminRequired && installWritten &&
        CanEnterCommand && Input.Length == 0 && Installer == null;

    /// <summary>仅重新准备同一文件的管理员安装草稿，不自动发送。</summary>
    public IRelayCommand RetryInstallCommand { get; }

    /// <summary>再次检查最新输出和输入状态，避免覆盖新输入或向密码提示回填命令。</summary>
    private void PrepareAdminRetry()
    {
        Render();
        if (!CanRetryInstall || pendingInstall is not { CanElevate: true } plan) return;
        ResetInstallRetry();
        PrepareInstall(plan with { UseAdmin = true });
    }

    /// <summary>新输入、切换模式或断开会话时取消旧安装的重试资格。</summary>
    private void ResetInstallRetry()
    {
        if (pendingInstall == null) return;
        pendingInstall = null;
        adminRequired = installWritten = false;
        OnPropertyChanged(nameof(CanRetryInstall));
    }

    /// <summary>当前会话的有界纯文本回显。</summary>
    public string Output => Frame.Text;

    /// <summary>同一批次的输出和颜色。进度行仅颜色变化时也通知视图。</summary>
    public TerminalFrame Frame
    {
        get => GetProperty(() => Frame) ?? TerminalFrame.Empty;
        private set
        {
            SetProperty(() => Frame, value);
            OnPropertyChanged(nameof(Output));
        }
    }

    /// <summary>连接状态、输入校验或错误提示，不包含命令与认证信息。</summary>
    public string Status
    {
        get => GetProperty(() => Status) ?? "";
        private set => SetProperty(() => Status, value);
    }

    /// <summary>命令台已可输入时返回真。</summary>
    public bool Connected
    {
        get => GetProperty(() => Connected);
        private set
        {
            SetProperty(() => Connected, value);
            NotifyInput();
            InterruptCommand.NotifyCanExecuteChanged();
            ReconnectCommand.NotifyCanExecuteChanged();
        }
    }

    /// <summary>只有普通输入模式允许编辑命令及调取历史。</summary>
    public bool CanEnterCommand => Connected && mode == TerminalInputMode.Command;

    /// <summary>只在当前会话明确请求 sudo 密码时启用独立的掩码输入。</summary>
    public bool SudoPrompt => Connected && mode == TerminalInputMode.Sudo;

    /// <summary>同步输入控件、发送按钮和历史导航的可用状态。</summary>
    private void NotifyInput()
    {
        OnPropertyChanged(nameof(CanEnterCommand));
        OnPropertyChanged(nameof(SudoPrompt));
        SendCommand.NotifyCanExecuteChanged();
        PreviousCommand.NotifyCanExecuteChanged();
        NextCommand.NotifyCanExecuteChanged();
    }

    /// <summary>切换输入通道，丢弃未发送的草稿，不把普通文本带入密码提示。</summary>
    /// <param name="next">新一轮输入可用的通道。</param>
    private void SetMode(TerminalInputMode next)
    {
        if (mode == next) return;
        ResetInstallRetry();
        mode = next;
        Input = draft = "";
        cursor = history.Count;
        NotifyInput();
        Relocalize();
    }

    /// <summary>发送单行命令，允许空行回应终端提示。</summary>
    public IAsyncRelayCommand SendCommand { get; }

    /// <summary>向当前伪终端发送一次 Ctrl+C。</summary>
    public IAsyncRelayCommand InterruptCommand { get; }

    /// <summary>仅清空本地显示，不执行远程命令。</summary>
    public IRelayCommand ClearCommand { get; }

    /// <summary>主动复制当前可见的终端内容。</summary>
    public IAsyncRelayCommand CopyCommand { get; }

    /// <summary>丢弃旧会话并重新登录，不重放输入。</summary>
    public IAsyncRelayCommand ReconnectCommand { get; }

    /// <summary>查看上一条本次会话的历史输入。</summary>
    public IRelayCommand PreviousCommand { get; }

    /// <summary>查看下一条历史输入或恢复原始草稿。</summary>
    public IRelayCommand NextCommand { get; }

    /// <summary>进入命令台或手动重连，离线演示永远不创建网络连接。</summary>
    /// <returns>首次连接完成或给出连接失败提示的任务。</returns>
    public async Task StartAsync()
    {
        if (disposed) return;
        Stop();
        buffer = new TerminalBuffer();
        if (preview)
        {
            Connected = true;
            Status = Translate("离线演示", "Offline preview");
            buffer.Append(Translate("仅模拟 pwd、echo 和 demo，不执行命令。", "Simulated pwd, echo and demo only. No commands run.") + PreviewPrompt);
            Render();
            return;
        }
        TerminalSession current;
        try
        {
            current = new TerminalSession(Server);
        }
        catch (Exception ex) when (ex is InvalidDataException or InvalidOperationException)
        {
            Status = ex.Message;
            return;
        }
        session = current;
        ReconnectCommand.NotifyCanExecuteChanged();
        Status = Translate("正在打开命令台…", "Opening terminal…");
        try
        {
            await current.OpenAsync();
        }
        catch
        {
            await FinishAsync(current, true);
            return;
        }
        if (session != current)
        {
            await ReleaseAsync(current);
            return;
        }
        Connected = true;
        Status = Translate("已连接", "Connected");
        _ = MonitorAsync(current);
    }

    /// <summary>持续读取远程输出，界面每秒最多刷新十次，旧会话退出后不再回写。</summary>
    /// <param name="current">本轮连接独享的会话。</param>
    /// <returns>连接结束并完成资源释放的任务。</returns>
    private async Task MonitorAsync(TerminalSession current)
    {
        bool failed = false;
        try
        {
            var reading = current.ReadAsync(buffer);
            while (!reading.IsCompleted && session == current)
            {
                await Task.Delay(100);
                if (session == current) Render();
            }
            await reading;
        }
        catch { failed = true; }
        await FinishAsync(current, failed);
    }

    /// <summary>仅当前通道可改变界面。区分服务器退出 Shell 与 SSH 登录失败或断开。</summary>
    /// <param name="current">已结束的通道。</param>
    /// <param name="failed">本次操作是否异常中断。</param>
    /// <returns>资源清理完成的任务。</returns>
    private async Task FinishAsync(TerminalSession current, bool failed)
    {
        if (session == current)
        {
            Render();
            session = null;
            Connected = false;
            ForgetInput();
            bool lost = !current.IsConnected;
            Status = lost ? Translate("SSH 已断开，请重新测试连接。", "SSH disconnected. Test the connection again.")
                : failed ? Translate("无法使用远程终端，请重连。", "Terminal unavailable. Reconnect to try again.")
                : Translate("终端已退出，可重新连接。", "Shell exited. Reconnect to start again.");
            if (lost) disconnected();
        }
        await ReleaseAsync(current);
    }

    /// <summary>后台清理已结束的通道，避免阻塞界面或将旧会话错误转发到新页面。</summary>
    /// <param name="current">不再接收输入的旧会话。</param>
    /// <returns>清理任务。</returns>
    private static async Task ReleaseAsync(TerminalSession current)
    {
        try { await Task.Run(current.Dispose); }
        catch { /* 连接关闭后只释放资源，不再写入界面或重试命令。 */ }
    }

    /// <summary>粘贴内容不完整时提醒用户，保留当前输入和连接。</summary>
    internal void RejectPaste() => Status = Translate("请粘贴单行内容，最多 4096 个字符。", "Paste one line, up to 4096 characters.");

    /// <summary>语言切换时仅刷新当前连接提示，保留终端输出与历史。</summary>
    internal void Relocalize()
    {
        if (Connected)
            Status = mode switch
            {
                TerminalInputMode.Sudo => Translate("请核对 sudo 提示后输入密码", "Verify the sudo prompt before typing"),
                TerminalInputMode.Blocked => Translate("无法确认认证提示", "Unrecognized authentication prompt"),
                TerminalInputMode.Waiting => Translate("等待服务器响应…", "Waiting for server…"),
                _ => preview ? Translate("离线演示", "Offline preview") : Translate("已连接", "Connected")
            };
        else if (session != null)
            Status = Translate("正在打开命令台…", "Opening terminal…");
    }

    /// <summary>仅接收本次手动填写的口令。提交前重新检查提示，独立发送一次，不回填、记录或重试。</summary>
    /// <param name="password">掩码框中的单行内容，首尾空格原样保留。</param>
    /// <returns>等待本次写入完成的任务，不代表服务器认证成功。</returns>
    internal async Task SubmitPasswordAsync(string password)
    {
        if (disposed || !SudoPrompt) return;
        if (Render())
        {
            if (SudoPrompt) Status = Translate("提示已更新，请重新核对后输入。", "Prompt changed. Verify before re-entering.");
            return;
        }
        if (password.Length is 0 or > 4096 || password.Any(char.IsControl))
        {
            Status = Translate("请输入单行 sudo 密码。", "Enter a single-line sudo password.");
            return;
        }
        SetMode(TerminalInputMode.Waiting);
        if (preview)
        {
            buffer.Append(PreviewPrompt);
            Render();
            return;
        }
        await WriteAsync(password + "\r");
    }

    /// <summary>向已验证的当前终端写入一次，失败时断开原会话，不把输入转移至新会话。</summary>
    /// <param name="text">已验证的单行内容及回车，或中断字符。</param>
    /// <returns>输入是否已提交给仍有效的当前会话。</returns>
    private async Task<bool> WriteAsync(string text)
    {
        var current = session;
        if (current == null) return false;
        try
        {
            Server.RequireVerifiedConnection();
            await current.WriteAsync(text);
            return session == current;
        }
        catch
        {
            if (session == current) await current.CancelAsync();
            return false;
        }
    }

    /// <summary>处理普通命令或中断。普通输入不能代替密码框，也不自动填写已保存的口令。</summary>
    /// <param name="interrupt">为真时仅发送中断字符。</param>
    /// <returns>单次发送任务。</returns>
    private async Task SendAsync(bool interrupt)
    {
        if (!Connected || disposed || !interrupt && !CanEnterCommand) return;
        Render();
        if (!interrupt && !CanEnterCommand) return;
        string line = Input;
        if (!interrupt && (line.Length > 4096 || line.Any(char.IsControl)))
        {
            Status = Translate("仅支持最多 4096 个字符的单行输入。", "Enter a single line of up to 4096 characters.");
            return;
        }
        if (!interrupt && (ContainsCredential(line, Server.Secret) || ContainsCredential(line, Server.SudoPassword)))
        {
            Input = "";
            Status = Translate("普通命令框不能发送密码，请等待 sudo 密码框。", "Wait for the sudo password field. Do not type passwords as commands.");
            return;
        }
        if (!interrupt && stagedCommand is { } command &&
            (command.RequiresConfirmation || command.RequiresAdmin || line != stagedLine))
        {
            var target = Server;
            int generation = Generation;
            bool run = await dialogs.ConfirmAsync(Translate("确认执行快捷命令", "Confirm quick command"),
                $"{target.Name} · {target.User}@{target.Host}:{target.Port}\n{command.Name}\n\n{line}");
            Render();
            if (!run || disposed || !ReferenceEquals(target, Server) || generation != Generation ||
                !CanEnterCommand || !ReferenceEquals(command, stagedCommand) || Input != line)
                return;
            if (command.ServiceAction.Length != 0 && line == stagedLine && !preview)
            {
                if (RunServiceAsync == null) return;
                Input = "";
                Status = Translate("请在运行日志中查看服务操作结果。", "See the activity log for service results.");
                await RunServiceAsync(target, command);
                return;
            }
        }
        var installing = Installer;
        ResetInstallRetry();
        Input = "";
        if (!interrupt && installing is { CanElevate: true } && line == installing.Command)
            pendingInstall = installing;
        if (interrupt && !CanEnterCommand) SetMode(TerminalInputMode.Waiting);
        if (preview)
        {
            string reply = line switch
            {
                "pwd" => "\u001b[36m/home/deploy\u001b[0m",
                "demo" => "\u001b[1;33mUbuntu\u001b[0m · \u001b[1;36mSnet.Deploy\u001b[0m",
                "echo" or "" => "",
                _ when line.StartsWith("echo ", StringComparison.Ordinal) => line[5..],
                _ => Translate("仅支持 pwd、echo 和 demo。", "Only pwd, echo and demo are simulated.")
            };
            buffer.Append((interrupt ? "^C" : line + "\n" + reply) + PreviewPrompt);
            Render();
        }
        else if (!await WriteAsync(interrupt ? "\u0003" : line + "\r"))
        {
            if (ReferenceEquals(pendingInstall, installing)) ResetInstallRetry();
            return;
        }
        if (installing != null && ReferenceEquals(pendingInstall, installing))
        {
            // 远端输出可能先于异步写入完成。两项都成立时才提供重试。
            installWritten = true;
            if (adminRequired) OnPropertyChanged(nameof(CanRetryInstall));
        }
        Relocalize();
        if (!interrupt && installing == null && !string.IsNullOrWhiteSpace(line) && !line.StartsWith(' ') && !IsSensitive(line) && history.LastOrDefault() != line)
        {
            if (history.Count == 50) history.RemoveAt(0);
            history.Add(line);
        }
        cursor = history.Count;
        draft = "";
    }

    /// <summary>识别常见中英文交互密码提示，避免把下一条输入当成凭据提交。</summary>
    /// <param name="text">已滤除控制字符的终端输出。</param>
    /// <returns>末行处于口令询问状态时返回真。</returns>
    internal static bool IsPasswordPrompt(string text)
    {
        var last = text.AsSpan(text.LastIndexOf('\n') + 1).TrimEnd();
        return !last.IsEmpty && last[^1] is ':' or '：' or '?' &&
            (last.Contains("password", StringComparison.OrdinalIgnoreCase) || last.Contains("passphrase", StringComparison.OrdinalIgnoreCase)
            || last.Contains("密码", StringComparison.Ordinal) || last.Contains("口令", StringComparison.Ordinal) ||
            last.Contains("verification code", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>识别已配置的口令，短口令只做全行比对，以免阻断无关输入。</summary>
    /// <param name="line">用户输入。</param>
    /// <param name="credential">当前本机账户保存的凭据。</param>
    /// <returns>包含当前凭据时返回真。</returns>
    private static bool ContainsCredential(string line, string credential) =>
        credential.Length > 0 && (line.Trim() == credential || credential.Length >= 4 && line.Contains(credential, StringComparison.Ordinal));

    /// <summary>不将疑似包含密钥、令牌或口令的输入加入会话历史。</summary>
    /// <param name="line">已发送的命令。</param>
    /// <returns>需要跳过历史记录时返回真。</returns>
    private static bool IsSensitive(string line) =>
        line.Contains("pass", StringComparison.OrdinalIgnoreCase) || line.Contains("token", StringComparison.OrdinalIgnoreCase)
        || line.Contains("secret", StringComparison.OrdinalIgnoreCase) || line.Contains("key", StringComparison.OrdinalIgnoreCase)
        || line.Contains("authorization", StringComparison.OrdinalIgnoreCase);

    /// <summary>仅回填输入框，用户仍需按回车才能执行。</summary>
    /// <param name="delta">相对历史位置，负数为向前。</param>
    private void Navigate(int delta)
    {
        if (!CanEnterCommand || history.Count == 0) return;
        if (cursor == history.Count) draft = Input;
        cursor = Math.Clamp(cursor + delta, 0, history.Count);
        Input = cursor == history.Count ? draft : history[cursor];
    }

    /// <summary>仅当收到新数据时更新输出，提交口令时用来排除过期的提示。</summary>
    /// <returns>本次是否收到了用户尚未看到的内容。</returns>
    private bool Render()
    {
        if (buffer.ReadChanges(out int lines, out var spans) is not { } text) return false;
        ApplyOutput(text, lines, spans);
        return true;
    }

    /// <summary>按终端最后一行选择输入方式，仅放行明确的 sudo 密码提示。</summary>
    /// <param name="text">已过滤终端控制序列的完整显示快照。</param>
    /// <param name="lines">本次新增的完整输出行数，不解析上次的错误。</param>
    /// <param name="spans">显示样式，绝不参与认证提示和安装器消息识别。</param>
    internal void ApplyOutput(string text, int lines = 0, TerminalSpan[]? spans = null)
    {
        Frame = new TerminalFrame(text, spans ?? []);
        if (!IsPasswordPrompt(text))
        {
            SetMode(TerminalInputMode.Command);
            if (pendingInstall != null && !adminRequired && lines > 0 && RemoteInstaller.RequiresAdmin(text, lines))
            {
                adminRequired = true;
                if (installWritten) OnPropertyChanged(nameof(CanRetryInstall));
            }
            return;
        }
        var last = text.AsSpan(text.LastIndexOf('\n') + 1).Trim();
        bool sudo = (last.StartsWith("[sudo]", StringComparison.Ordinal) ||
                     last.StartsWith("[sudo: authenticate]", StringComparison.Ordinal)) &&
                    (last.Contains("password", StringComparison.OrdinalIgnoreCase) || last.Contains("密码", StringComparison.Ordinal));
        SetMode(sudo ? TerminalInputMode.Sudo : TerminalInputMode.Blocked);
    }

    /// <summary>清空当前输出与待显示内容。</summary>
    private void Clear()
    {
        ResetInstallRetry();
        buffer.Clear();
        Frame = TerminalFrame.Empty;
        if (SudoPrompt) SetMode(TerminalInputMode.Blocked);
    }

    /// <summary>复制当前终端的纯文本，剪贴板异常不影响会话。</summary>
    /// <returns>复制任务。</returns>
    private async Task CopyAsync()
    {
        if (disposed || Output.Length == 0) return;
        var source = buffer;
        try { await dialogs.CopyAsync(Output); }
        catch
        {
            if (!disposed && buffer == source) Status = Translate("复制失败，请重试。", "Could not copy. Try again.");
        }
    }

    /// <summary>丢弃输入、草稿与历史，不在下一个会话中恢复。</summary>
    private void ForgetInput()
    {
        ResetInstallRetry();
        Input = draft = "";
        history.Clear();
        cursor = 0;
    }

    /// <summary>先解除通道归属再触发取消，避免迟到的输出或异常污染新窗口。</summary>
    private void Stop()
    {
        Generation++;
        var previous = session;
        session = null;
        if (previous != null) _ = previous.CancelAsync();
        Connected = false;
        mode = TerminalInputMode.Command;
        ForgetInput();
        Clear();
    }

    /// <summary>离开页签、切换服务器或关闭窗口时释放终端。</summary>
    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        Stop();
    }
}
