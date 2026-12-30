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
    public static Task<string> RunAsync(Target server, IReadOnlyList<PackageProfile> profiles,
        Func<Target, Remote, bool, CancellationToken, Task> ensureRuntime, Func<Target, Task<string>> build,
        Action<string, string> log, Action<int> advance, CancellationToken token) =>
        RunTrackedAsync(server, profiles, ensureRuntime, build, log, advance, null, 0, token);

    /// <summary>按顺序发布并将每个包的远端上传应答与本次部署关联。</summary>
    /// <param name="server">目标服务器。</param>
    /// <param name="profiles">关联的部署包。</param>
    /// <param name="ensureRuntime">检查或安装运行环境。</param>
    /// <param name="build">准备部署包。</param>
    /// <param name="log">写入分阶段日志。</param>
    /// <param name="advance">通知当前部署阶段。</param>
    /// <param name="trackUpload">每个包开始上传时接收独立的进度记录。</param>
    /// <param name="backupLimit">各部署目录在验证成功后保留的备份数，零表示关闭清理。</param>
    /// <param name="token">本次部署的取消令牌。</param>
    /// <returns>全部包部署完成的摘要。</returns>
    internal static async Task<string> RunTrackedAsync(Target server, IReadOnlyList<PackageProfile> profiles,
        Func<Target, Remote, bool, CancellationToken, Task> ensureRuntime, Func<Target, Task<string>> build,
        Action<string, string> log, Action<int> advance, Action<UploadProgress>? trackUpload, int backupLimit, CancellationToken token)
    {
        if (server.Pin == "")
            throw new InvalidOperationException(Translate("请先测试连接并确认指纹", "Test connection and verify host key first"));
        PackageCatalog.Materialize([server], profiles);
        var prepared = new List<(Target Target, string File, DeploymentLog Context)>();
        foreach (var profile in PackageCatalog.Resolve(server, profiles))
        {
            token.ThrowIfCancellationRequested();
            var target = profile.Bind(server);
            var context = new DeploymentLog(server.Name, profile.Name);
            try
            {
                advance(1);
                log(context.Format(Translate("正在预检 ", "Checking ") + target.Unit), "Deploy");
                bool web = await Task.Run(() => SourceInfo.CheckPrerequisites(target), token);
                await using var remote = new Remote(target);
                await ensureRuntime(target, remote, web, token);
                server.Arch = target.Arch;
                await remote.ApplyAsync("check", Guid.NewGuid().ToString("N"), token);
                advance(2);
                log(context.Format(Translate("正在准备部署包", "Preparing package")), "Build");
                var file = await build(target).WaitAsync(token);
                if (!web && await Task.Run(() => SourceInfo.RequiresWeb(file, target.Entry), token))
                    await ensureRuntime(target, remote, true, token);
                prepared.Add((target, file, context));
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                throw new InvalidOperationException(context.ProgramMessage(ex.Message), ex);
            }
        }
        int done = 0;
        foreach (var (target, file, context) in prepared)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                advance(3);
                await using var remote = new Remote(target) { TrackUpload = trackUpload, BackupRetentionLimit = backupLimit };
                bool uploaded = false;
                var result = await remote.UploadAsync(file, message => log(context.Format(message), uploaded ? "Deploy" : "SFTP"),
                    token, () => { uploaded = true; advance(4); });
                done++;
                foreach (var line in result.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    log(context.Format(line), "Info");
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                var summary = Translate($"已完成 {done}/{prepared.Count}", $"Completed {done}/{prepared.Count}");
                throw new InvalidOperationException(context.ProgramMessage(summary + " · " + ex.Message), ex);
            }
        }
        return Translate($"已部署 {done} 个包", $"Deployed {done} packages");
    }
}
