namespace Snet.Deploy;

/// <summary>只允许在可见的命令台中维护当前主机的交互会话。</summary>
internal sealed partial class MainWindowModel
{
    /// <summary>命令台要求与资源监控一致的连接验证。</summary>
    public bool TerminalVisible => Tab == 5 && HasConnection(Current);

    /// <summary>命令输入和输出仅绑定当前会话。</summary>
    public TerminalViewModel? Terminal
    {
        get => GetProperty(() => Terminal);
        private set => SetProperty(() => Terminal, value);
    }

    /// <summary>进入页签或完成连接后接续当前工作，禁止旧会话的异步回调修改新页面。</summary>
    /// <param name="installer">只交给本次新建的终端，重连不恢复安装命令。</param>
    void ResumeServerTools(RemoteInstaller? installer = null)
    {
        if (closing || Current is not { } target)
            return;
        if (FilesVisible && Files == null)
            OpenFiles(target);
        if (NetworkVisible && Network == null && networkSource == null)
            _ = LoadNetworkAsync(target);
        if (!TerminalVisible || Terminal != null)
            return;
        TerminalViewModel? session = null;
        session = new TerminalViewModel(target, preview, dialogs, () =>
        {
            // FinishAsync 已在界面线程核对通道归属。切包后通知当前记录，避免更新旧目标。
            if (!closing && Terminal == session && Current is { } current && ReferenceEquals(current, session?.Server))
                MarkDisconnected(current);
        });
        Terminal = session;
        _ = RunGuardedAsync(async () =>
        {
            await session.StartAsync();
            if (installer != null && !closing && Terminal == session && ReferenceEquals(Current, session.Server))
                session.PrepareInstall(installer);
        });
    }

    /// <summary>更新断线主机和统一的连接提示，禁止使用失效的会话。</summary>
    /// <param name="target">出现实际 SSH 断线的当前服务器。</param>
    void MarkDisconnected(Target target)
    {
        target.SshVerified = false;
        if (!active.ContainsKey(target))
            target.State = "离线";
        UpdateRow(target);
        NotifyDetails();
    }

    /// <summary>先断开界面绑定，再释放交互通道及其历史记录。</summary>
    void CloseTerminal()
    {
        var session = Terminal;
        Terminal = null;
        session?.Dispose();
    }
}
