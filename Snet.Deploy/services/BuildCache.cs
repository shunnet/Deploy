namespace Snet.Deploy;

/// <summary>
/// 在同一批次内复用相同来源、架构、入口和目标框架的发布包。
/// </summary>
/// <param name="token">上层传入的取消令牌。</param>
sealed class BuildCache(CancellationToken token) : IDisposable
{
    readonly string root = Directory.CreateTempSubdirectory("snet-").FullName;
    readonly Dictionary<(string, int, string, string), Task<string>> builds = [];

    /// <summary>
    /// 获取本批次内可共享的构建任务，首次请求时启动构建。
    /// </summary>
    /// <param name="t">当前操作的服务器。</param>
    /// <returns>校验通过的本地 ZIP 文件路径。</returns>
    public Task<string> GetPackageAsync(Target t)
    {
        var key = (t.Source, t.Net, t.Arch, t.Entry);
        if (!builds.TryGetValue(key, out var task))
            builds[key] = task = Task.Run(() => Package.BuildAsync(t, Path.Combine(root, Guid.NewGuid().ToString("N")), token));
        return task;
    }

    /// <summary>
    /// 等待所有共享构建结束，防止提前清理仍在写入的发布目录。
    /// </summary>
    /// <returns>跟踪操作完成、取消或失败的任务。</returns>
    public async Task FinishAsync()
    {
        try
        {
            await Task.WhenAll(builds.Values);
        }
        catch { }
    }

    /// <summary>
    /// 清理本批次独占的本机临时发布目录。
    /// </summary>
    public void Dispose()
    {
        try
        {
            Directory.Delete(root, true);
        }
        catch (IOException) { }
    }
}
