namespace Snet.Deploy;

/// <summary>
/// 在同一批次内复用相同来源、架构、入口和目标框架的发布包。
/// </summary>
/// <param name="token">上层传入的取消令牌。</param>
sealed class BuildCache(CancellationToken token) : IAsyncDisposable
{
    readonly Lazy<string> root = new(() => Directory.CreateTempSubdirectory("snet-").FullName);
    readonly Dictionary<(string, int, string, string), Task<string>> builds = [];
    readonly Lock gate = new();
    bool closed;

    /// <summary>
    /// 获取本批次内可共享的构建任务，首次请求时启动构建。
    /// </summary>
    /// <param name="t">当前操作的服务器。</param>
    /// <returns>校验通过的本地 ZIP 文件路径。</returns>
    public Task<string> GetPackageAsync(Target t)
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(closed, this);
            var key = (t.Source, t.Net, t.Arch, t.Entry);
            if (!builds.TryGetValue(key, out var task))
            {
                var target = t with { };
                builds[key] = task = Task.Run(() => Package.BuildAsync(target,
                    Path.Combine(root.Value, Guid.NewGuid().ToString("N")), token), token);
            }
            return task;
        }
    }

    /// <summary>
    /// 关闭缓存并等待共享构建退出，异常和取消路径也在后台清理本批临时文件。
    /// </summary>
    /// <returns>所有构建结束并完成清理的任务。</returns>
    public async ValueTask DisposeAsync()
    {
        Task[] pending;
        lock (gate)
        {
            if (closed) return;
            closed = true;
            pending = [.. builds.Values];
        }
        // 发布失败由等待该包的服务器报告。取消单台服务器不会取消其他主机复用的构建。
        await Task.WhenAll(pending).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        if (!root.IsValueCreated) return;
        try
        {
            await Task.Run(() => Directory.Delete(root.Value, true)).ConfigureAwait(false);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }
}
