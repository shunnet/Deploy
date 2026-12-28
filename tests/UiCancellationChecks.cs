using Snet.Deploy;

/// <summary>用独立回调模拟 SSH 通道延迟关闭，检查界面线程退出和资源回收顺序。</summary>
internal static class UiCancellationChecks
{
    /// <summary>确认取消立即可见、迟到的回调不会阻塞请求，且重复取消不会绕过清理等待。</summary>
    /// <returns>离线回归结束的任务。</returns>
    internal static async Task RunAsync()
    {
        var timeout = TimeSpan.FromSeconds(10);
        var operation = new UiCancellation();
        using var finish = new ManualResetEventSlim();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        bool timedOut = false;
        using var registration = operation.Token.Register(() =>
        {
            started.SetResult();
            timedOut = !finish.Wait(timeout);
        });
        Task cleanup;
        try
        {
            UiCancellation.Request(operation);
            if (!operation.IsCancellationRequested)
                throw new InvalidOperationException("A superseded request was still active.");
            UiCancellation.Request(operation);
            await started.Task.WaitAsync(timeout);
            cleanup = operation.DisposeAsync().AsTask();
            if (cleanup.IsCompleted)
                throw new InvalidOperationException("Token source was released before callbacks finished.");
        }
        finally { finish.Set(); }
        await cleanup.WaitAsync(timeout);
        if (timedOut)
            throw new InvalidOperationException("The caller waited for a blocking cancellation callback.");
        Console.WriteLine("OK cancellation signals immediately and waits for callbacks only during cleanup");

        var disconnected = new UiCancellation();
        using var failed = disconnected.Token.Register(() => throw new IOException("simulated disconnect"));
        UiCancellation.Request(disconnected);
        await disconnected.DisposeAsync();
        Console.WriteLine("OK cancellation observes a disconnected channel without interrupting cleanup");

        using var parent = new CancellationTokenSource();
        await using var linked = new UiCancellation(parent: parent.Token);
        parent.Cancel();
        if (!linked.Token.IsCancellationRequested)
            throw new InvalidOperationException("A stopped deployment reservation was not propagated.");
        Console.WriteLine("OK a stopped parent prevents new work");
    }
}
