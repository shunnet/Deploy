namespace Snet.Deploy;

/// <summary>统一确认批次、管理执行预约，并在同一批次内共享发布包。</summary>
internal sealed partial class MainWindowModel
{
    readonly Dictionary<Guid, UploadProgress> deploymentUploads = [];
    readonly Dictionary<Guid, (string Name, UploadProgress? Upload)> deployingPackages = [];

    /// <summary>
    /// 确认当前项目的目标集合后分批执行，遵循失败停止策略。
    /// </summary>
    /// <param name="retry">为真时通过历史选择未完成的发布单。</param>
    /// <param name="resume">从任务窗口显式选中的原始计划。</param>
    /// <returns>批次确认、执行和释放预约的任务。</returns>
    Task BatchAsync(bool retry, ReleaseRun? resume = null) => RunGuardedAsync(async () =>
    {
        if (batch != null || !Writable())
            return;
        if (retry && resume == null)
        {
            resume = await PickReleaseAsync(true);
            if (resume == null || closing || batch != null) return;
        }
        var targets = resume?.Resolve(Visible(), packages) ?? DeploymentReservations.SelectTargets(Visible(), false);
        if (targets.Length == 0)
        {
            Log(App.Translate("没有符合条件的服务器"));
            return;
        }
        // 批量部署及重试均使用启动时的同一份策略，运行期间的调整只影响下次任务。
        int parallelLimit = ParallelLimit;
        bool stopAfterFailure = StopAfterFailure;
        int backupLimit = BackupRetentionLimit;
        var plan = resume ?? PlanRelease(targets);
        var summary = plan.Tasks.Where(job => job.Stage != ReleaseStep.Completed)
            .Select(job => job.Endpoint + " / " + job.Package + " · " + job.Status);
        if (!await dialogs.ConfirmAsync(App.Translate("确认批量部署"),
            App.Format("DeployTargetsSearchOnlyLocatesServersFormat", targets.Length) +
            string.Join("\n", summary)))
            return;
        await using var c = new UiCancellation(lifetime.Token);
        if (batch != null || closing || !Reserve(targets, c.Token))
            return;
        batch = c;
        try
        {
            if (resume == null) await releases.CreateAsync(plan);
            var session = new ReleaseSession(plan, releases, c.Token);
            await using var cache = new BuildCache(c.Token, session);
            foreach (var group in targets.Chunk(parallelLimit))
            {
                if (c.IsCancellationRequested)
                    break;
                var results = await Task.WhenAll(group.Select(t => DeployReservedAsync(t, cache, backupLimit, session)));
                if (stopAfterFailure && results.Contains(false))
                {
                    Log(App.Translate("BatchIncompleteSubsequentBatchesStopped"), "Warn");
                    break;
                }
            }
        }
        finally
        {
            batch = null;
            Release(targets);
        }
    });

    /// <summary>
    /// 为独立发布启动专属构建任务。
    /// </summary>
    /// <param name="t">当前操作的服务器。</param>
    /// <returns>单机发布及回收临时文件的任务。</returns>
    internal Task DeployOneAsync(Target t) => RunGuardedAsync(async () =>
    {
        if (!Writable() || !Reserve([t], lifetime.Token))
            return;
        try
        {
            var plan = PlanRelease([t]);
            int limit = BackupRetentionLimit;
            await releases.CreateAsync(plan);
            await DeployReservedAsync(t, null, limit, new ReleaseSession(plan, releases, reservations.Token(t)));
        }
        finally { Release([t]); }
    });

    /// <summary>先核对所有确认过的实例，避免启动一半后发现目标忙或已被替换。</summary>
    /// <param name="targets">确认框包含的服务器集合。</param>
    /// <param name="token">所属批次或会话的取消令牌。</param>
    /// <returns>整批预约成功时返回真。</returns>
    bool Reserve(Target[] targets, CancellationToken token)
    {
        var live = items.ToHashSet(ReferenceEqualityComparer.Instance);
        if (reservations.Reserve(targets, target => !live.Contains(target) || !CanDeploy(target) || !target.Approved, token) is { } blocked)
        {
            Log(blocked.Name + (blocked.State == TargetState.Offline
                ? App.Translate("ServerOfflineReconnectBeforeDeploying")
                : App.Translate("BusyChangedOrUnapprovedTargetDeployment")), "Warn", target: blocked);
            return false;
        }
        foreach (var row in Rows)
            row.Update();
        return true;
    }

    /// <summary>释放预约，并在预检页仍可见时补做用户等待的检查。</summary>
    /// <param name="targets">本次请求已预约的服务器。</param>
    void Release(Target[] targets)
    {
        reservations.Release(targets);
        foreach (var row in Rows)
            row.Update();
        ResumePreflight();
        NotifyDetails();
    }

    /// <summary>让只读操作先退出并释放连接，取消队列项时不创建新连接。</summary>
    /// <param name="target">待发布的服务器。</param>
    /// <param name="cache">共享构建缓存，单机发布时为空。</param>
    /// <param name="backupLimit">启动本次部署时的每个服务备份保留数，零表示关闭清理。</param>
    /// <param name="session">包含逐包状态和产物摘要的发布单。</param>
    /// <returns>所有包完成部署时返回真。</returns>
    async Task<bool> DeployReservedAsync(Target target, BuildCache? cache, int backupLimit, ReleaseSession session)
    {
        var token = reservations.Token(target);
        if (token.IsCancellationRequested)
            return false;
        if (active.TryGetValue(target, out var running))
        {
            var completed = completion[target].Task;
            UiCancellation.Request(running);
            await completed;
        }
        return !token.IsCancellationRequested && await DeployAsync(target, cache, backupLimit, session, token);
    }

    /// <summary>
    /// 完成远程预检、本地构建、上传、服务注册和健康验证。
    /// </summary>
    /// <param name="t">当前操作的服务器。</param>
    /// <param name="cache">批次共享构建缓存，独立部署时为空。</param>
    /// <param name="backupLimit">同一批次各服务共用的备份保留数，零表示关闭清理。</param>
    /// <param name="session">当前批次共享的任务记录。</param>
    /// <param name="parent">上层批次的取消令牌。</param>
    /// <returns>操作完成后返回是否成功。</returns>
    Task<bool> DeployAsync(Target t, BuildCache? cache, int backupLimit, ReleaseSession session, CancellationToken parent) => RunOperationAsync(t, TargetState.Deploying, async ct =>
    {
        var selected = PackageCatalog.Resolve(t, packages);
        await using var single = cache == null ? new BuildCache(ct, session) : null;
        try
        {
            return await PackageRollout.RunTrackedAsync(t, selected, (target, remote, web, token) => EnsureRuntimeAsync(target, remote, token, web),
                target => (cache ?? single!).GetPackageAsync(target), (msg, level) => Log(msg, level, t), stage => Advance(t, stage),
                progress =>
                {
                    deploymentUploads[t.SessionId] = progress;
                    deployingPackages[t.SessionId] = (deployingPackages[t.SessionId].Name, progress);
                }, backupLimit, RefreshPackageSources, ct,
                // 首个应答前保留上一包心跳宽限，托盘则必须立即清除上一包的进度。
                name => deployingPackages[t.SessionId] = (name, null), session);
        }
        finally
        {
            deploymentUploads.Remove(t.SessionId);
            deployingPackages.Remove(t.SessionId);
        }
    }, TargetState.Deployed, parent);
}
