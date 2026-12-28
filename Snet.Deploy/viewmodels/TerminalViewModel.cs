namespace Snet.Deploy;

/// <summary>管理当前服务器的命令台。每次切换或重连独享输出缓存和输入历史，不写入工作区与运行日志。</summary>
internal sealed class TerminalViewModel : BindNotify, IDisposable
{
    private readonly Target target;
    private readonly bool preview;
    private readonly IDesktopDialogs dialogs;
    private readonly Action disconnected;
    private readonly List<string> history = [];
    private TerminalSession? session;
    private TerminalBuffer buffer = new();
    private string draft = "";
    private int cursor;
    private bool disposed;
    private bool awaitingCredential;

    /// <summary>绑定当前服务器和窗口服务，等待工作台进入命令台再建立通道。</summary>
    /// <param name="target">工作台选中的服务器。</param>
    /// <param name="preview">离线演示仅对预定义输入产生模拟文本。</param>
    /// <param name="dialogs">仅提供显式复制所需的剪贴板服务。</param>
    /// <param name="disconnected">SSH 登录失败或传输已断开时通知工作台。</param>
    public TerminalViewModel(Target target, bool preview, IDesktopDialogs dialogs, Action disconnected)
    {
        this.target = target;
        this.preview = preview;
        this.dialogs = dialogs;
        this.disconnected = disconnected;
        SendCommand = new AsyncRelayCommand(() => SendAsync(false), () => Connected);
        InterruptCommand = new AsyncRelayCommand(() => SendAsync(true), () => Connected);
        ClearCommand = new RelayCommand(Clear);
        CopyCommand = new AsyncRelayCommand(CopyAsync);
        ReconnectCommand = new AsyncRelayCommand(StartAsync, () => !disposed && (session == null || Connected));
        PreviousCommand = new RelayCommand(() => Navigate(-1));
        NextCommand = new RelayCommand(() => Navigate(1));
    }

    /// <summary>尚未发送的单行输入。</summary>
    public string Input
    {
        get => GetProperty(() => Input) ?? "";
        set => SetProperty(() => Input, value);
    }

    /// <summary>当前会话的有界纯文本回显。</summary>
    public string Output
    {
        get => GetProperty(() => Output) ?? "";
        private set => SetProperty(() => Output, value);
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
            SendCommand.NotifyCanExecuteChanged();
            InterruptCommand.NotifyCanExecuteChanged();
            ReconnectCommand.NotifyCanExecuteChanged();
        }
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
            buffer.Append(Translate("仅模拟 pwd、echo 和 demo，不执行命令。", "Simulated pwd, echo and demo only. No commands run.") + "\n$ ");
            Render();
            return;
        }
        TerminalSession current;
        try
        {
            current = new TerminalSession(target);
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
    internal void RejectPaste() => Status = Translate("请粘贴单行命令，最多 4096 个字符。", "Paste one line, up to 4096 characters.");

    /// <summary>语言切换时仅刷新当前连接提示，保留终端输出与历史。</summary>
    internal void Relocalize()
    {
        if (Connected)
            Status = preview ? Translate("离线演示", "Offline preview") : Translate("已连接", "Connected");
        else if (session != null)
            Status = Translate("正在打开命令台…", "Opening terminal…");
    }

    /// <summary>发送一次手动输入，不把 SSH 或 sudo 密码作为终端应答，不在本地重复回显。</summary>
    /// <param name="interrupt">为真时仅发送中断字符。</param>
    /// <returns>单次发送任务。</returns>
    private async Task SendAsync(bool interrupt)
    {
        if (!Connected || disposed) return;
        var current = session;
        string line = Input;
        Render();
        if (!interrupt && (line.Length > 4096 || line.Any(char.IsControl)))
        {
            Status = Translate("仅支持最多 4096 个字符的单行输入。", "Enter a single line of up to 4096 characters.");
            return;
        }
        if (!interrupt && (awaitingCredential || ContainsCredential(line, target.Secret) || ContainsCredential(line, target.SudoPassword)))
        {
            Input = "";
            Status = Translate("不支持输入密码，请按 Ctrl+C 取消。", "Password input is disabled. Press Ctrl+C to cancel.");
            return;
        }
        Input = "";
        if (preview)
        {
            string reply = line switch
            {
                "pwd" => "/home/deploy",
                "demo" => "Ubuntu · Snet.Deploy",
                "echo" or "" => "",
                _ when line.StartsWith("echo ", StringComparison.Ordinal) => line[5..],
                _ => Translate("仅支持 pwd、echo 和 demo。", "Only pwd, echo and demo are simulated.")
            };
            buffer.Append(interrupt ? "^C\n$ " : line + "\n" + reply + "\n$ ");
            Render();
        }
        else
        {
            if (current == null || !target.SshVerified || !target.Approved || string.IsNullOrWhiteSpace(target.Pin)) return;
            try { await current.WriteAsync(interrupt ? "\u0003" : line + "\r"); }
            catch
            {
                if (session == current) await current.CancelAsync();
                return;
            }
            if (session != current) return;
        }
        Status = preview ? Translate("离线演示", "Offline preview") : Translate("已连接", "Connected");
        if (!interrupt && !string.IsNullOrWhiteSpace(line) && !line.StartsWith(' ') && !IsSensitive(line) && history.LastOrDefault() != line)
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
        string last = text[(text.LastIndexOf('\n') + 1)..].TrimEnd();
        return (last.EndsWith(':') || last.EndsWith('：') || last.EndsWith('?')) &&
            (last.Contains("password", StringComparison.OrdinalIgnoreCase) || last.Contains("passphrase", StringComparison.OrdinalIgnoreCase)
            || last.Contains("密码") || last.Contains("口令") || last.Contains("verification code", StringComparison.OrdinalIgnoreCase));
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
        if (!Connected || history.Count == 0) return;
        if (cursor == history.Count) draft = Input;
        cursor = Math.Clamp(cursor + delta, 0, history.Count);
        Input = cursor == history.Count ? draft : history[cursor];
    }

    /// <summary>仅当收到新数据时更新输出。</summary>
    private void Render()
    {
        if (buffer.ReadChanges() is not { } text) return;
        awaitingCredential = IsPasswordPrompt(text);
        Output = text;
    }

    /// <summary>清空当前输出与待显示内容。</summary>
    private void Clear()
    {
        buffer.Clear();
        Output = "";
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
        Input = draft = "";
        history.Clear();
        cursor = 0;
    }

    /// <summary>先解除通道归属再触发取消，避免迟到的输出或异常污染新窗口。</summary>
    private void Stop()
    {
        var previous = session;
        session = null;
        if (previous != null) _ = previous.CancelAsync();
        awaitingCredential = false;
        Connected = false;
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
