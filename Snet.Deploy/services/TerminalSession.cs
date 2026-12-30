using System.Text;
using Renci.SshNet;

namespace Snet.Deploy;

/// <summary>独占一个已核对主机指纹的 SSH 伪终端，保留服务器登录 Shell 的工作目录与会话环境。</summary>
internal sealed class TerminalSession : IDisposable
{
    private readonly Remote remote;
    private readonly CancellationTokenSource lifetime = new();
    private readonly object writeGate = new();
    private CancellationTokenRegistration registration;
    private ShellStream? shell;

    /// <summary>固定本次连接的目标副本，防止切换服务器后复用旧通道。</summary>
    /// <param name="target">通过工作台验证的服务器。</param>
    internal TerminalSession(Target target)
    {
        target.RequireVerifiedConnection();
        remote = new Remote(target with { });
    }

    /// <summary>SSH 传输层仍连接时返回真，正常退出 Shell 不应影响已验证的服务器状态。</summary>
    internal bool IsConnected => !lifetime.IsCancellationRequested && remote.IsConnected;

    /// <summary>建立独立 SSH 连接并向服务器申请行式终端，不向 Shell 预先发送命令或凭据。</summary>
    /// <returns>登录 Shell 已就绪的任务。</returns>
    internal async Task OpenAsync()
    {
        var token = lifetime.Token;
        var client = await remote.OpenShellAsync(token).ConfigureAwait(false);
        // SSH.NET 的 PTY 创建与读取是同步阻塞调用，取消时关闭传输以唤醒它们。
        registration = token.Register(() =>
        {
            try { shell?.Dispose(); }
            finally { client.Dispose(); }
        });
        shell = await Task.Run(() => client.CreateShellStream("xterm-256color", 120, 40, 0, 0, 8192), token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
    }

    /// <summary>用当前终端独享的后台线程排空同步读取流，避免等待远端输出时长期占用线程池。</summary>
    /// <param name="buffer">当前会话独享的界面输出缓存。</param>
    /// <returns>读取至 Shell 退出、连接中断或本地取消时完成的任务。</returns>
    internal Task ReadAsync(TerminalBuffer buffer)
    {
        var token = lifetime.Token;
        return Task.Factory.StartNew(() => Read(shell!, buffer, token), token,
            TaskCreationOptions.LongRunning | TaskCreationOptions.DenyChildAttach, TaskScheduler.Default);
    }

    /// <summary>按块读取并解码数据，不按行等待或在界面线程排队每一条输出。</summary>
    /// <param name="source">持续连接的字节流，由创建者管理生命周期。</param>
    /// <param name="buffer">有界的显示缓存。</param>
    /// <param name="token">页面切换或重连触发的取消令牌。</param>
    internal static void Read(Stream source, TerminalBuffer buffer, CancellationToken token)
    {
        var decoder = Encoding.UTF8.GetDecoder();
        var bytes = new byte[4096];
        var characters = new char[Encoding.UTF8.GetMaxCharCount(bytes.Length)];
        while (!token.IsCancellationRequested)
        {
            int received = source.Read(bytes, 0, bytes.Length);
            int length = decoder.GetChars(bytes, 0, received, characters, 0, received == 0);
            buffer.Append(characters.AsSpan(0, length));
            if (received == 0) break;
        }
    }

    /// <summary>每次只写入一条手工输入或一次中断，不排队重试，也不自动填写远程提示。</summary>
    /// <param name="text">以回车结束的单行输入或 Ctrl+C。</param>
    /// <returns>输入已刷新到终端的任务。</returns>
    internal Task WriteAsync(string text)
    {
        var token = lifetime.Token;
        return Task.Run(() =>
        {
            lock (writeGate)
            {
                token.ThrowIfCancellationRequested();
                shell!.Write(text);
                shell.Flush();
            }
        }, token);
    }

    /// <summary>立即使待写入的数据失效，后台关闭连接以解除阻塞，避免界面线程等待网络。</summary>
    /// <returns>完成取消和连接关闭回调的任务。</returns>
    internal async Task CancelAsync()
    {
        try { await lifetime.CancelAsync().ConfigureAwait(false); }
        catch (AggregateException) { /* 关闭已断开的通道可能失败，释放阶段仍会回收连接。 */ }
    }

    /// <summary>在连接或读取退出后统一释放 SSH、终端和取消注册。</summary>
    public void Dispose()
    {
        using (lifetime)
        using (remote)
        using (shell)
            registration.Dispose();
    }
}
