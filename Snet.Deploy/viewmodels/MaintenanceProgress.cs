using System.Collections.Concurrent;

namespace Snet.Deploy;

/// <summary>并发生产的终态先入队，窗口按固定节奏批量提取，结束时主动排空。</summary>
internal sealed class MaintenanceProgress : IProgress<MaintenanceResult>
{
    readonly ConcurrentQueue<MaintenanceResult> pending = new();

    /// <summary>后台任务提交单个完成项，无须访问 Dispatcher。</summary>
    /// <param name="value">单项终态。</param>
    public void Report(MaintenanceResult value) => pending.Enqueue(value);

    /// <summary>在界面线程提取可用记录，不等待生产者。</summary>
    /// <returns>当前可读的运维结果。</returns>
    public IEnumerable<MaintenanceResult> Drain()
    {
        while (pending.TryDequeue(out var value))
            yield return value;
    }
}
