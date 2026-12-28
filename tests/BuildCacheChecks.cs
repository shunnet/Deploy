using Snet.Deploy;

/// <summary>使用离线发布的示例 ZIP 验证多主机构建复用、取消与临时目录回收。</summary>
internal static class BuildCacheChecks
{
    /// <summary>并发模拟多台服务器请求同一包，确保关闭后没有仍在写入的任务。</summary>
    /// <param name="target">测试程序生成的本地 ZIP 配置。</param>
    /// <returns>共享构建和取消路径均完成清理的任务。</returns>
    public static async Task RunAsync(Target target)
    {
        var requests = new Task<string>[32];
        await using (var cache = new BuildCache(CancellationToken.None))
        {
            Parallel.For(0, requests.Length, index =>
                requests[index] = cache.GetPackageAsync(target with { Name = $"Node {index}" }));
            if (requests.Any(task => !ReferenceEquals(task, requests[0])))
                throw new InvalidOperationException("Duplicate builds for the same package");
        }
        if (!requests[0].IsCompletedSuccessfully)
            throw new InvalidOperationException("Cache closed before the pending build completed");
        var zip = await requests[0];
        if (Directory.Exists(Path.GetDirectoryName(zip)) || !File.Exists(target.Source))
            throw new InvalidOperationException("Cache cleanup did not preserve only the source package");
        Console.WriteLine("OK concurrent package requests share one build and drain before cleanup");

        await using var cancelled = new BuildCache(new CancellationToken(true));
        try
        {
            await cancelled.GetPackageAsync(target);
            throw new InvalidOperationException("Cancelled package request completed");
        }
        catch (OperationCanceledException)
        {
            Console.WriteLine("OK cancelled build cache skips package creation");
        }
    }
}
