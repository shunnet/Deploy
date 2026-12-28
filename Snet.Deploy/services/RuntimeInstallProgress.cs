using System.Diagnostics;
using System.Threading.Channels;

namespace Snet.Deploy;

/// <summary>把安装器的后台通知合并到调用方上下文，长时间静默时报告真实耗时。</summary>
internal static class RuntimeInstallProgress
{
    /// <summary>持续跟踪同一次安装直到命令完成。不会启动额外 SSH 请求或推算虚假百分比。</summary>
    /// <param name="install">接收阶段回调并执行已确认的安装操作。</param>
    /// <param name="initial">执行前的依赖名称提示。</param>
    /// <param name="report">在调用方上下文更新日志及当前阶段。</param>
    /// <param name="token">请求取消后抑制尚未显示的消息，仍等待命令自身结束。</param>
    /// <returns>包含最后一条阶段消息及原始命令异常的跟踪任务。</returns>
    internal static async Task WatchAsync(Func<Action<string>, Task> install, string initial,
        Action<string> report, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var interval = TimeSpan.FromSeconds(10);
        var updates = Channel.CreateBounded<string>(new BoundedChannelOptions(32)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true,
            SingleWriter = true
        });
        var watch = Stopwatch.StartNew();
        var stage = initial;
        report(stage);
        var work = install(message => updates.Writer.TryWrite(message));
        var last = TimeSpan.Zero;
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(250));
        while (true)
        {
            bool completed = work.IsCompleted;
            if (token.IsCancellationRequested)
                break;
            while (updates.Reader.TryRead(out var next))
            {
                if (next == stage)
                    continue;
                stage = next;
                last = watch.Elapsed;
                report(stage);
            }
            if (completed)
                break;
            var elapsed = watch.Elapsed;
            if (elapsed - last >= interval)
            {
                last = elapsed;
                report(stage + Translate($" · 已用时 {(int)elapsed.TotalSeconds} 秒", $" · Elapsed {(int)elapsed.TotalSeconds} s"));
            }
            await Task.WhenAny(work, timer.WaitForNextTickAsync().AsTask());
        }
        await work;
        token.ThrowIfCancellationRequested();
    }
}
