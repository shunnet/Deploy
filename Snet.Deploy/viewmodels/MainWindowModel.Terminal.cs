using System.Windows.Threading;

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
    void ResumeServerTools()
    {
        if (closing || Current is not { } target)
            return;
        if (FilesVisible && Files == null)
            OpenFiles(target);
        if (NetworkVisible && Network == null && networkSource == null)
            _ = LoadNetworkAsync(target);
        if (!TerminalVisible || Terminal != null)
            return;
        var dispatcher = Dispatcher.CurrentDispatcher;
        TerminalViewModel? session = null;
        session = new TerminalViewModel(target, preview, dialogs, () => dispatcher.InvokeAsync(() =>
        {
            if (!closing && Terminal == session && ReferenceEquals(Current, target))
                MarkDisconnected(target);
        }));
        Terminal = session;
        _ = RunGuardedAsync(session.StartAsync);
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
