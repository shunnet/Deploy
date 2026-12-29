using Renci.SshNet.Common;
using Snet.Deploy;

/// <summary>用内存管道和可控会话验证 SSH 心跳，不登录服务器或操作本机网卡。</summary>
internal static class SshHeartbeatChecks
{
    /// <summary>检查认证前置条件、心跳应答、重试上限、超时与取消。</summary>
    /// <param name="check">宿主提供的断言和报告委托。</param>
    /// <returns>全部离线验证结束后的任务。</returns>
    internal static async Task RunAsync(Action<bool, string> check)
    {
        using var guard = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        var token = guard.Token;
        var sample = new Target { Host = "127.0.0.1", Approved = true, SshVerified = true, Pin = "local-test" };
        foreach (var target in new[] { sample with { Approved = false }, sample with { SshVerified = false }, sample with { Pin = "" } })
        {
            var before = target with { };
            try
            {
                await SshHeartbeat.WatchAsync(target, token);
                throw new Exception("Unverified heartbeat started");
            }
            catch (InvalidOperationException)
            {
                check(target == before, "Heartbeat rejects an unapproved, unverified or unpinned target without mutation");
            }
        }
        await CheckEchoAsync(check, token);
        await CheckStartupAsync(check, token);
        await CheckRetryAsync(check, token);
        await CheckStopAsync(check, token);
    }

    /// <summary>使用 SSH.NET 实际输出管道，确认空读、登录提示及过期字符不会触发续期。</summary>
    /// <param name="check">宿主断言。</param>
    /// <param name="token">整个检查的时间上限。</param>
    /// <returns>本轮收到正确回显并关闭命令后的任务。</returns>
    static async Task CheckEchoAsync(Action<bool, string> check, CancellationToken token)
    {
        using var input = new PipeStream();
        using var output = new PipeStream();
        var execution = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var echo = SshHeartbeat.EchoAsync(input, output, execution.Task, () => execution.TrySetResult(), token);
        check(input.Length == 2 && input.ReadByte() == 1 && input.ReadByte() == 10,
            "Heartbeat only sends one marker and a newline");
        await Task.Delay(150, token);
        output.Write("banner\n"u8);
        output.WriteByte(2);
        while (output.Length != 0)
            await Task.Delay(10, token);
        check(!execution.Task.IsCompleted && input.Length == 0, "Empty, unrelated and stale replies do not confirm or queue new probes");
        output.WriteByte(1);
        await echo.WaitAsync(token);
        check(execution.Task.IsCompletedSuccessfully, "Matching SSH echo acknowledges the active probe and channel EOF exits promptly");
    }

    /// <summary>首次认证允许比平时的回显更慢，收到首个响应后立即使用短时限。</summary>
    /// <param name="check">宿主断言。</param>
    /// <param name="token">整个检查的时间上限。</param>
    /// <returns>模拟慢握手后确认静默通道被正确回收的任务。</returns>
    static async Task CheckStartupAsync(Action<bool, string> check, CancellationToken token)
    {
        int attempts = 0;
        bool verified = false;
        var elapsed = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            await SshHeartbeat.WatchAsync(async (confirm, stop) =>
            {
                if (Interlocked.Increment(ref attempts) == 1)
                {
                    await Task.Delay(300, stop);
                    verified = true;
                    confirm();
                }
                await Task.Delay(Timeout.Infinite, stop);
            }, TimeSpan.FromMilliseconds(150), token, TimeSpan.FromSeconds(5));
            throw new Exception("Expected an expired connection after the slow handshake");
        }
        catch (TimeoutException)
        {
            check(verified && attempts == 2 && elapsed.Elapsed < TimeSpan.FromSeconds(5),
                "A slow initial SSH handshake gets its own budget and cannot delay subsequent failure detection");
        }
    }

    /// <summary>验证短时故障只重连一次，恢复后可再验证，认证失败不会再次尝试。</summary>
    /// <param name="check">宿主断言。</param>
    /// <param name="token">整个检查的时间上限。</param>
    /// <returns>所有模拟会话退出后的任务。</returns>
    static async Task CheckRetryAsync(Action<bool, string> check, CancellationToken token)
    {
        foreach (var failure in new Exception[] { new InvalidOperationException(), new SshAuthenticationException("denied") })
        {
            int attempts = 0;
            try
            {
                await SshHeartbeat.WatchAsync((_, _) =>
                {
                    attempts++;
                    return Task.FromException(failure);
                }, TimeSpan.FromSeconds(2), token);
                throw new Exception("Expected a trust or authentication failure");
            }
            catch (Exception error) when (ReferenceEquals(failure, error))
            {
                check(attempts == 1, "Host verification and authentication errors do not cause login retries");
            }
        }

        int sessions = 0;
        try
        {
            await SshHeartbeat.WatchAsync((confirm, _) =>
            {
                if (++sessions == 2)
                {
                    confirm();
                    confirm();
                }
                return Task.FromException(new IOException("disconnected"));
            }, TimeSpan.FromSeconds(2), token);
            throw new Exception("Missing heartbeat disconnect");
        }
        catch (IOException)
        {
            check(sessions == 3, "A recovered heartbeat earns one retry, persistent loss ends monitoring");
        }
    }

    /// <summary>模拟网线拔除时没有任何输出及 SSH.NET 迟迟不退出，验证独立超时与外部取消的区别。</summary>
    /// <param name="check">宿主断言。</param>
    /// <param name="token">整个检查的时间上限。</param>
    /// <returns>超时、取消和迟到任务的清理验证。</returns>
    static async Task CheckStopAsync(Action<bool, string> check, CancellationToken token)
    {
        int opened = 0, closed = 0;
        var released = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            await SshHeartbeat.WatchAsync(async (_, ct) =>
            {
                Interlocked.Increment(ref opened);
                try { await Task.Delay(Timeout.Infinite, ct); }
                finally
                {
                    if (Interlocked.Increment(ref closed) == 2)
                        released.TrySetResult();
                }
            }, TimeSpan.FromMilliseconds(250), token);
            throw new Exception("Silent channel did not time out");
        }
        catch (TimeoutException)
        {
            await released.Task.WaitAsync(token);
            check(opened == 2 && closed == 2, "Silent SSH channel times out, retries once and releases both sessions");
        }

        using var stop = CancellationTokenSource.CreateLinkedTokenSource(token);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var late = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var watch = SshHeartbeat.WatchAsync(async (confirm, ct) =>
        {
            started.TrySetResult();
            await late.Task;
            confirm();
            finished.TrySetResult();
            ct.ThrowIfCancellationRequested();
        }, TimeSpan.FromSeconds(5), stop.Token);
        await started.Task.WaitAsync(token);
        stop.Cancel();
        try
        {
            await watch.WaitAsync(token);
            throw new Exception("Heartbeat ignored caller cancellation");
        }
        catch (OperationCanceledException error) when (error.CancellationToken == stop.Token && !token.IsCancellationRequested)
        {
            check(!finished.Task.IsCompleted, "Caller cancellation returns without waiting for a stuck SSH cleanup");
        }
        finally
        {
            late.TrySetResult();
            await finished.Task.WaitAsync(token);
        }
    }
}
