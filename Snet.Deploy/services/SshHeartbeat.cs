using System.Net.Sockets;
using Renci.SshNet.Common;

namespace Snet.Deploy;

/// <summary>用独立、固定主机指纹的 SSH 回显通道跟踪已认证服务器，绝不重放业务命令。</summary>
internal static class SshHeartbeat
{
    static readonly TimeSpan interval = TimeSpan.FromSeconds(1);
    static readonly TimeSpan warningDelay = TimeSpan.FromSeconds(3);

    /// <summary>已认证通道等待单次回显的上限，包含短时延迟提示后的等待时间。</summary>
    internal static TimeSpan ResponseTimeout { get; } = TimeSpan.FromSeconds(10);

    /// <summary>冻结本次认证的连接参数，持续检测服务器是否仍能响应 SSH 请求。</summary>
    /// <param name="target">本机已批准且本次会话已验证的服务器。</param>
    /// <param name="token">重新认证、删除目标或关闭程序时结束当前监视。</param>
    /// <param name="delay">仅在进入延迟等待或收到有效恢复回显时报告一次。</param>
    /// <returns>正常监视时持续运行，取消或确认失联时结束的任务。</returns>
    internal static async Task WatchAsync(Target target, CancellationToken token, IProgress<bool>? delay = null)
    {
        token.ThrowIfCancellationRequested();
        var snapshot = target with { };
        snapshot.RequireVerifiedConnection();
        int waiting = 0;
        void Report(bool slow)
        {
            int value = slow ? 1 : 0;
            if (Interlocked.Exchange(ref waiting, value) != value && !token.IsCancellationRequested)
                delay?.Report(slow);
        }
        await WatchAsync((ready, confirm, ct) => MonitorAsync(snapshot, ready, confirm, Report, ct), ResponseTimeout, token, TimeSpan.FromSeconds(8), interval)
            .ConfigureAwait(false);
    }

    /// <summary>判断独立心跳通道的故障能否通过其他通道复核。凭据或主机指纹错误不能被传输进度掩盖。</summary>
    /// <param name="error">独立心跳通道的异常。</param>
    /// <returns>只对传输中断或超时返回真。</returns>
    internal static bool IsTransient(Exception error) => error is IOException or SocketException or TimeoutException or
        SshConnectionException or SshOperationTimeoutException;

    /// <summary>每次握手分别计时。收到回显后给下轮探测保留完整的发送间隔和应答时限。</summary>
    /// <param name="session">启动独立通道，握手完成及收到回显时分别通知计时器。</param>
    /// <param name="timeout">发出探测后等待有效回显的时限。</param>
    /// <param name="token">停止所有尝试的外部令牌。</param>
    /// <param name="handshakeTimeout">建立 SSH 连接的时限，重连也需重新握手。</param>
    /// <param name="probeInterval">确认后到下次发送前的正常等待时间。</param>
    /// <returns>可在不接触网络的情况下验证取消、超时和短时中断的监视任务。</returns>
    internal static async Task WatchAsync(Func<Action, Action, CancellationToken, Task> session, TimeSpan timeout,
        CancellationToken token, TimeSpan? handshakeTimeout = null, TimeSpan? probeInterval = null)
    {
        var nextDeadline = timeout + probeInterval.GetValueOrDefault();
        bool retry = true;
        Task previous = Task.CompletedTask;
        while (true)
        {
            token.ThrowIfCancellationRequested();
            var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            var stop = new CancellationTokenSource();
            int confirmed = 0;
            void Ready()
            {
                if (!deadline.IsCancellationRequested)
                    deadline.CancelAfter(timeout);
            }

            void Confirm()
            {
                if (deadline.IsCancellationRequested)
                    return;
                Interlocked.Increment(ref confirmed);
                deadline.CancelAfter(nextDeadline);
            }

            // SSH.NET 打开通道和注销命令可能同步等待。监视时限与 SSH 取消回调必须互相独立。
            deadline.CancelAfter(handshakeTimeout ?? timeout);
            var worker = Task.Run(() => session(Ready, Confirm, stop.Token), stop.Token);
            try
            {
                await worker.WaitAsync(deadline.Token).ConfigureAwait(false);
                throw new IOException(Translate("SSH 心跳通道已关闭。", "The SSH heartbeat channel closed."));
            }
            catch (Exception error)
            {
                token.ThrowIfCancellationRequested();
                bool expired = error is OperationCanceledException && deadline.IsCancellationRequested;
                if (!expired && !IsTransient(error))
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
    /// <param name="ready">握手结束时切换至应答时限，不将握手当成有效回显。</param>
    /// <param name="confirm">只在服务器响应本轮请求时续期。</param>
    /// <param name="report">报告等待和恢复，握手成功本身不能证明回显已恢复。</param>
    /// <param name="token">中断握手及后续探测的令牌。</param>
    /// <returns>本次会话的监视和资源回收任务。</returns>
    static async Task MonitorAsync(Target target, Action ready, Action confirm, Action<bool> report, CancellationToken token)
    {
        void Received()
        {
            token.ThrowIfCancellationRequested();
            confirm();
            report(false);
        }

        await using var remote = new Remote(target);
        var client = await remote.OpenShellAsync(token).ConfigureAwait(false);
        ready();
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
                    await EchoAsync(input, command.OutputStream, execution, Received, token, () => report(true)).ConfigureAwait(false);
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
            await remote.RunAsync("true", token, (int)ResponseTimeout.TotalSeconds).ConfigureAwait(false);
            Received();
            await Task.Delay(interval, token).ConfigureAwait(false);
        }
    }

    /// <summary>交替发送两个非打印字符，只承认当前字符的回显。先检查 SSH.NET 管道可读长度，避免空读占用线程。</summary>
    /// <param name="input">仅本通道写入的命令标准输入。</param>
    /// <param name="output">仅本通道读取的 SSH.NET 输出管道。</param>
    /// <param name="execution">命令执行任务，用于及时响应远端主动断开。</param>
    /// <param name="confirm">收到本轮心跳原样回显时的确认操作。</param>
    /// <param name="token">中止本次连接的令牌。</param>
    /// <param name="slow">等待超过提示阈值时调用一次，继续等原请求，不重复登录。</param>
    /// <returns>命令退出或监视被取消时结束的任务。</returns>
    internal static async Task EchoAsync(Stream input, Stream output, Task execution, Action confirm, CancellationToken token, Action? slow = null)
    {
        byte[] pulse = [1, 10];
        var poll = TimeSpan.FromMilliseconds(100);
        while (!execution.IsCompleted)
        {
            token.ThrowIfCancellationRequested();
            long sent = System.Diagnostics.Stopwatch.GetTimestamp();
            bool warned = false;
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
                if (!warned && System.Diagnostics.Stopwatch.GetElapsedTime(sent) >= warningDelay)
                {
                    warned = true;
                    slow?.Invoke();
                }
            }
            confirm();
            pulse[0] = (byte)(3 - pulse[0]);
            await Task.WhenAny(execution, Task.Delay(interval, token)).ConfigureAwait(false);
        }
    }
}
