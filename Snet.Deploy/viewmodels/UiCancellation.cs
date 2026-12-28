namespace Snet.Deploy;

/// <summary>由界面线程管理的操作令牌。同步置位，后台通知 SSH 等可能阻塞的取消回调，结束后再释放。</summary>
/// <param name="lifetime">工作台会话令牌，可留空。</param>
/// <param name="parent">单台部署预约或文件传输的上层令牌。</param>
internal sealed class UiCancellation(CancellationToken lifetime = default, CancellationToken parent = default) : IAsyncDisposable
{
    private readonly CancellationTokenSource source = lifetime.CanBeCanceled || parent.CanBeCanceled
        ? CancellationTokenSource.CreateLinkedTokenSource(lifetime, parent) : new();
    private Task? cancellation;

    /// <summary>交由工作线程或异步 API 观察的取消令牌。</summary>
    public CancellationToken Token => source.Token;

    /// <summary>发出请求后立即为真，防止已离开的页面继续接收旧结果。</summary>
    public bool IsCancellationRequested => source.IsCancellationRequested;

    /// <summary>从 UI 线程发出一次取消信号，重复请求复用首个任务，避免丢失未结束的回调。</summary>
    /// <param name="operation">待取消的操作，空值表示当前没有活动任务。</param>
    public static void Request(UiCancellation? operation)
    {
        if (operation != null)
            operation.cancellation ??= operation.source.CancelAsync();
    }

    /// <summary>等待第三方取消回调结束再释放令牌源，观察断线异常但不记录用户数据。</summary>
    /// <returns>取消回调和资源释放已完成的任务。</returns>
    public async ValueTask DisposeAsync()
    {
        try
        {
            if (cancellation != null)
                await cancellation.ConfigureAwait(false);
        }
        catch (AggregateException error)
        {
            System.Diagnostics.Trace.TraceWarning("Cancellation callback failed: {0}", error.GetBaseException().GetType().Name);
        }
        finally { source.Dispose(); }
    }
}
