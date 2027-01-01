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
        RunTrackedAsync(server, profiles, ensureRuntime, build, log, advance, null, 0, null, token);

    /// <summary>按顺序发布并将每个包的远端上传应答与本次部署关联。</summary>
    /// <param name="server">目标服务器。</param>
    /// <param name="profiles">关联的部署包。</param>
    /// <param name="ensureRuntime">检查或安装运行环境。</param>
    /// <param name="build">准备部署包。</param>
    /// <param name="log">写入分阶段日志。</param>
    /// <param name="advance">通知当前部署阶段。</param>
    /// <param name="trackUpload">每个包开始上传时接收独立的进度记录。</param>
    /// <param name="backupLimit">各部署目录在验证成功后保留的备份数，零表示关闭清理。</param>
    /// <param name="sourceUnavailable">仅在本地来源检查失败时请求工作台刷新，不将 SSH 或构建异常标记为文件缺失。</param>
    /// <param name="token">本次部署的取消令牌。</param>
    /// <param name="trackPackage">通知当前处理的单个包名，避免用工作台选中项推断批次进度。</param>
    /// <param name="session">工作台创建的持久化发布单，独立调用方可不使用。</param>
    /// <returns>全部包部署完成的摘要。</returns>
    internal static async Task<string> RunTrackedAsync(Target server, IReadOnlyList<PackageProfile> profiles,
        Func<Target, Remote, bool, CancellationToken, Task> ensureRuntime, Func<Target, Task<string>> build,
        Action<string, string> log, Action<int> advance, Action<UploadProgress>? trackUpload, int backupLimit,
        Action? sourceUnavailable, CancellationToken token, Action<string>? trackPackage = null,
        ReleaseSession? session = null)
    {
        token.ThrowIfCancellationRequested();
        PackageCatalog.Materialize([server], profiles);
        var linked = PackageCatalog.Resolve(server, profiles);
        var selected = session?.Select(server, linked) ?? linked.ToArray();
        if (selected.Length == 0)
            throw new InvalidDataException(App.Translate("NoReleaseTasks"));
        if (session != null)
        {
            foreach (var profile in selected)
            {
                var target = profile.Bind(server);
                var checkpoint = session.Get(target);
                if (checkpoint.Settings != ReleaseTask.Create(server, profile).Settings)
                    throw new InvalidOperationException(App.Format("ReleaseChangedFormat", server.Name, profile.Name));
                if (checkpoint.Stage != ReleaseStep.Applying) continue;
                // 对断线结果先只读核对。远端已提交时，即使本地源已删除也不重新部署。
                await using var remote = new Remote(target);
                var inspection = await ReleaseInspection.ReadAsync(target, remote, token);
                if (inspection.State != "clean")
                    throw new InvalidOperationException(App.Translate("ReleaseCheckRecovery") + " " + inspection.Detail);
                if (checkpoint.Operation != Guid.Empty && inspection.Receipt == checkpoint.Operation)
                {
                    await session.RecordAsync(checkpoint with { Stage = ReleaseStep.Completed });
                    log(new DeploymentLog(server.Name, profile.Name).Format(App.Translate("ReleaseAlreadyDone")), "Deploy");
                }
                else if (inspection.Head != checkpoint.Previous)
                    throw new InvalidOperationException(App.Translate("ReleaseHeadChanged"));
            }
            selected = session.Select(server, linked);
            if (selected.Length == 0) return App.Translate("ReleaseAlreadyDone");
        }
        // 先验证整台主机的所有来源，避免后一个包失效时前一个包已安装远程依赖。
        // 仅复用本轮相同来源的检查结果，重试和下一台主机都重新读取文件。
        var sources = new Dictionary<(string Source, string Entry, int Net), bool>();
        foreach (var profile in selected)
        {
            token.ThrowIfCancellationRequested();
            var target = profile.Bind(server);
            var key = (target.Source, target.Entry, target.Net);
            if (sources.ContainsKey(key))
                continue;
            trackPackage?.Invoke(profile.Name);
            try
            {
                sources.Add(key, await Task.Run(() => SourceInfo.CheckPrerequisites(target, token), token));
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                token.ThrowIfCancellationRequested();
                sourceUnavailable?.Invoke();
                if (session != null && session.Get(target).Stage == ReleaseStep.Queued)
                    await session.RecordAsync(session.Get(target) with { Stage = ReleaseStep.Failed });
                var context = new DeploymentLog(server.Name, profile.Name);
                throw new InvalidOperationException(context.ProgramMessage(target.Source + " · " + SourceInfo.FailureDetail(target, ex)), ex);
            }
        }
        token.ThrowIfCancellationRequested();
        if (server.Pin == "")
            throw new InvalidOperationException(App.Translate("请先测试连接并确认指纹"));
        var prepared = new List<(Target Target, string File, DeploymentLog Context)>();
        foreach (var profile in selected)
        {
            token.ThrowIfCancellationRequested();
            var target = profile.Bind(server);
            var context = new DeploymentLog(server.Name, profile.Name);
            trackPackage?.Invoke(profile.Name);
            try
            {
                advance(1);
                log(context.Format(App.Format("CheckingServiceFormat", target.Unit)), "Deploy");
                bool web = sources[(target.Source, target.Entry, target.Net)];
                await using var remote = new Remote(target);
                await ensureRuntime(target, remote, web, token);
                server.Arch = target.Arch;
                await remote.ApplyAsync("check", Guid.NewGuid().ToString("N"), token);
                advance(2);
                log(context.Format(App.Translate("正在准备部署包")), "Build");
                var file = await build(target).WaitAsync(token);
                if (!web && await Task.Run(() => SourceInfo.RequiresWeb(file, target.Entry), token))
                    await ensureRuntime(target, remote, true, token);
                if (session != null)
                {
                    var inspection = await ReleaseInspection.ReadAsync(target, remote, token);
                    if (inspection.State != "clean")
                        throw new InvalidOperationException(App.Translate("ReleaseCheckRecovery") + " " + inspection.Detail);
                    var current = session.Get(target);
                    if (current.Digest.Length != 0 && current.Previous != inspection.Head)
                        throw new InvalidOperationException(App.Translate("ReleaseHeadChanged"));
                    await session.PrepareAsync(target, file, inspection.Head, token);
                }
                prepared.Add((target, file, context));
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                if (session != null && session.Get(target).Stage == ReleaseStep.Queued)
                    await session.RecordAsync(session.Get(target) with { Stage = ReleaseStep.Failed });
                throw new InvalidOperationException(context.ProgramMessage(ex.Message), ex);
            }
        }
        int done = 0;
        foreach (var (target, file, context) in prepared)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                trackPackage?.Invoke(selected[done].Name);
                token.ThrowIfCancellationRequested();
                advance(3);
                await using var remote = new Remote(target) { TrackUpload = trackUpload, BackupRetentionLimit = backupLimit };
                bool uploaded = false;
                var id = Guid.NewGuid();
                if (session != null)
                    await session.RecordAsync(session.Get(target) with { Operation = id, Stage = ReleaseStep.Applying });
                var result = await remote.UploadAsync(file, message => log(context.Format(message), uploaded ? "Deploy" : "SFTP"),
                    token, () => { uploaded = true; advance(4); }, id.ToString("N"), session?.Plan.Mode ?? DeploymentMode.Auto,
                    session?.FileHashes(file), session?.Get(target).Previous);
                if (session != null)
                    await session.RecordAsync(session.Get(target) with { Stage = ReleaseStep.Completed });
                done++;
                foreach (var line in result.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    log(context.Format(line), "Info");
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                var summary = App.Format("CompletedFormat", done, prepared.Count);
                throw new InvalidOperationException(context.ProgramMessage(summary + " · " + ex.Message), ex);
            }
        }
        return App.Format("DeployedPackagesFormat", done);
    }
}
