using System.Net.Sockets;
using Renci.SshNet.Common;

namespace Snet.Deploy;

/// <summary>用独立、固定主机指纹的 SSH 回显通道跟踪已认证服务器，绝不重放业务命令。</summary>
internal static class SshHeartbeat
{
    static readonly TimeSpan interval = TimeSpan.FromSeconds(1);

    /// <summary>冻结本次认证的连接参数，持续检测服务器是否仍能响应 SSH 请求。</summary>
    /// <param name="target">本机已批准且本次会话已验证的服务器。</param>
    /// <param name="token">重新认证、删除目标或关闭程序时结束当前监视。</param>
    /// <returns>正常监视时持续运行，取消或确认失联时结束的任务。</returns>
    internal static async Task WatchAsync(Target target, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var snapshot = target with { };
        snapshot.RequireVerifiedConnection();
        await WatchAsync((confirm, ct) => MonitorAsync(snapshot, confirm, ct), TimeSpan.FromSeconds(2), token, TimeSpan.FromSeconds(8))
            .ConfigureAwait(false);
    }

    /// <summary>限制首次握手及两次有效回显之间的等待时间。通信故障仅允许再验证一次，认证错误立即上报。</summary>
    /// <param name="session">启动一个独立通道，收到有效应答后调用确认委托。</param>
    /// <param name="timeout">持续收不到有效应答的时限。</param>
    /// <param name="token">停止所有尝试的外部令牌。</param>
    /// <param name="initialTimeout">首次 SSH 握手的独立预算，后续确认断线时仍用短时限。</param>
    /// <returns>可在不接触网络的情况下验证取消、超时和短时中断的监视任务。</returns>
    internal static async Task WatchAsync(Func<Action, CancellationToken, Task> session, TimeSpan timeout,
        CancellationToken token, TimeSpan? initialTimeout = null)
    {
        bool retry = true;
        Task previous = Task.CompletedTask;
        while (true)
        {
            token.ThrowIfCancellationRequested();
            var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            var stop = new CancellationTokenSource();
            int confirmed = 0;
            void Confirm()
            {
                if (deadline.IsCancellationRequested)
                    return;
                Interlocked.Increment(ref confirmed);
                deadline.CancelAfter(timeout);
            }

            // SSH.NET 打开通道和注销命令可能同步等待。监视时限与 SSH 取消回调必须互相独立。
            deadline.CancelAfter(retry && initialTimeout.HasValue ? initialTimeout.Value : timeout);
            var worker = Task.Run(() => session(Confirm, stop.Token), stop.Token);
            try
            {
                await worker.WaitAsync(deadline.Token).ConfigureAwait(false);
                throw new IOException(Translate("SSH 心跳通道已关闭。", "The SSH heartbeat channel closed."));
            }
            catch (Exception error)
            {
                token.ThrowIfCancellationRequested();
                bool expired = error is OperationCanceledException && deadline.IsCancellationRequested;
                if (!expired && error is not (IOException or SocketException or TimeoutException or
                    SshConnectionException or SshOperationTimeoutException))
                    throw;
                // 只有连续收到两次回显且上次清理已结束才恢复重试机会，避免频繁掉线时循环登录。
                if (!previous.IsCompleted || !retry && Volatile.Read(ref confirmed) < 2)
                {
                    if (expired)
                        throw new TimeoutException(Translate("SSH 心跳超时。", "SSH heartbeat timed out."));
                    throw;
                }
                retry = false;
            }
            finally
            {
                previous = StopAsync(stop, deadline, worker);
            }
            await Task.Delay(200, token).ConfigureAwait(false);
        }
    }

    /// <summary>在后台通知停止，等实际 SSH 操作退出再释放令牌，同时观察晚到的失败结果。</summary>
    /// <param name="stop">专供 SSH.NET 的取消源。</param>
    /// <param name="deadline">独立的心跳超时源。</param>
    /// <param name="worker">拥有本次连接及命令生命周期的任务。</param>
    /// <returns>通道和令牌全部释放后完成的任务。</returns>
    static async Task StopAsync(CancellationTokenSource stop, CancellationTokenSource deadline, Task worker)
    {
        using (stop)
        using (deadline)
        {
            await stop.CancelAsync().ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            await worker.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }

    /// <summary>复用一次登录和一个非交互命令。只在远端不支持常驻回显时退回同一连接的空命令。</summary>
    /// <param name="target">本次监视的已验证连接快照。</param>
    /// <param name="confirm">只在服务器响应本轮请求时续期。</param>
    /// <param name="token">中断握手及后续探测的令牌。</param>
    /// <returns>本次会话的监视和资源回收任务。</returns>
    static async Task MonitorAsync(Target target, Action confirm, CancellationToken token)
    {
        await using var remote = new Remote(target);
        var client = await remote.OpenShellAsync(token).ConfigureAwait(false);
        Task execution = Task.CompletedTask;
        try
        {
            // 只用 Ubuntu shell 内建命令，无文件写入，不按采样周期反复拉起进程。
            using var command = client.CreateCommand("while IFS= read -r p; do printf '%s' \"$p\"; done");
            execution = command.ExecuteAsync(token);
            if (!execution.IsCompleted)
            {
                try
                {
                    using var input = command.CreateInputStream();
                    await EchoAsync(input, command.OutputStream, execution, confirm, token).ConfigureAwait(false);
                }
                catch (InvalidOperationException) when (execution.IsCompletedSuccessfully)
                {
                    // 命令在打开输入流前已退出，仍需通过下面的空命令核实会话。
                }
            }
            await execution.ConfigureAwait(false);
        }
        finally
        {
            await execution.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }

        while (true)
        {
            token.ThrowIfCancellationRequested();
            await remote.RunAsync("true", token, 2).ConfigureAwait(false);
            confirm();
            await Task.Delay(interval, token).ConfigureAwait(false);
        }
    }

    /// <summary>交替发送两个非打印字符，只承认当前字符的回显。先检查 SSH.NET 管道可读长度，避免空读占用线程。</summary>
    /// <param name="input">仅本通道写入的命令标准输入。</param>
    /// <param name="output">仅本通道读取的 SSH.NET 输出管道。</param>
    /// <param name="execution">命令执行任务，用于及时响应远端主动断开。</param>
    /// <param name="confirm">收到本轮心跳原样回显时的确认操作。</param>
    /// <param name="token">中止本次连接的令牌。</param>
    /// <returns>命令退出或监视被取消时结束的任务。</returns>
    internal static async Task EchoAsync(Stream input, Stream output, Task execution, Action confirm, CancellationToken token)
    {
        byte[] pulse = [1, 10];
        var poll = TimeSpan.FromMilliseconds(100);
        while (!execution.IsCompleted)
        {
            token.ThrowIfCancellationRequested();
            input.Write(pulse);
            while (true)
            {
                await Task.WhenAny(execution, Task.Delay(poll, token)).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                if (execution.IsCompleted)
                    return;
                bool received = false;
                // 只消费当前缓冲的字节，忽略登录提示和上轮残余输出。迟到时短轮询，绝不堆积请求。
                for (long remaining = output.Length; remaining > 0; remaining--)
                {
                    int value = output.ReadByte();
                    if (value < 0)
                        break;
                    received |= value == pulse[0];
                }
                if (received)
                    break;
            }
            confirm();
            pulse[0] = (byte)(3 - pulse[0]);
            await Task.WhenAny(execution, Task.Delay(interval, token)).ConfigureAwait(false);
        }
    }
}
