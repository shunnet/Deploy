namespace Snet.Deploy;

/// <summary>同一服务器顺序发布多个包，只有全部完成才标记服务器成功。</summary>
public static class PackageRollout
{
    /// <summary>先预检全部服务及构建来源，再逐包安装。出现故障时保留已成功的独立服务。</summary>
    /// <param name="server">目标主机及其包关联。</param>
    /// <param name="profiles">可用的部署包。</param>
    /// <param name="ensureRuntime">检测运行环境并按需请求安装的回调。</param>
    /// <param name="build">构建或复用本地 ZIP 的回调。</param>
    /// <param name="log">记录消息及类别的回调。</param>
    /// <param name="advance">通知当前发布阶段的回调。</param>
    /// <param name="token">本次部署的取消令牌。</param>
    /// <returns>已完成部署的包数量摘要。</returns>
    public static async Task<string> RunAsync(Target server, IReadOnlyList<PackageProfile> profiles,
        Func<Target, Remote, bool, CancellationToken, Task> ensureRuntime, Func<Target, Task<string>> build,
        Action<string, string> log, Action<int> advance, CancellationToken token)
    {
        if (server.Pin == "")
            throw new InvalidOperationException(Translate("请先测试连接并确认指纹", "Test connection and verify host key first"));
        PackageCatalog.Materialize([server], profiles);
        var prepared = new List<(Target Target, string File, string Label)>();
        foreach (var profile in PackageCatalog.Resolve(server, profiles))
        {
            token.ThrowIfCancellationRequested();
            var target = profile.Bind(server);
            string label = server.Name + " / " + profile.Name + " · ";
            try
            {
                advance(1);
                log(label + target.Unit, "Deploy");
                bool web = await Task.Run(() => SourceInfo.CheckPrerequisites(target), token);
                using var remote = new Remote(target);
                await ensureRuntime(target, remote, web, token);
                server.Arch = target.Arch;
                await remote.ApplyAsync("check", Guid.NewGuid().ToString("N"), token);
                advance(2);
                log(label + Translate("正在生成部署包", "Building package"), "Build");
                var file = await build(target).WaitAsync(token);
                if (!web && await Task.Run(() => SourceInfo.RequiresWeb(file, target.Entry), token))
                    await ensureRuntime(target, remote, true, token);
                prepared.Add((target, file, label));
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                throw new InvalidOperationException(label + ex.Message, ex);
            }
        }
        int done = 0;
        foreach (var (target, file, label) in prepared)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                advance(3);
                using var remote = new Remote(target);
                bool uploaded = false;
                var result = await remote.UploadAsync(file, message => log(label + message, uploaded ? "Deploy" : "SFTP"),
                    token, () => { uploaded = true; advance(4); });
                done++;
                log(label + result, "Info");
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                throw new InvalidOperationException($"{done}/{prepared.Count} · " + label + ex.Message, ex);
            }
        }
        return Translate($"已部署 {done} 个包", $"Deployed {done} packages");
    }
}
