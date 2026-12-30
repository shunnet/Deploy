namespace Snet.Deploy;

/// <summary>统一确认批次、管理执行预约，并在同一批次内共享发布包。</summary>
internal sealed partial class MainWindowModel
{
    readonly Dictionary<Guid, UploadProgress> deploymentUploads = [];
    readonly Dictionary<Guid, (string Name, UploadProgress? Upload)> deployingPackages = [];

    /// <summary>
    /// 确认当前项目的目标集合后分批执行，遵循失败停止策略。
    /// </summary>
    /// <param name="retry">为真时只处理部署失败的目标。</param>
    /// <returns>批次确认、执行和释放预约的任务。</returns>
    Task BatchAsync(bool retry) => RunGuardedAsync(async () =>
    {
        if (batch != null || !Writable())
            return;
        var targets = DeploymentReservations.SelectTargets(Visible(), retry);
        if (targets.Length == 0)
        {
            Log(Translate("没有符合条件的服务器", "No matching targets"));
            return;
        }
        // 批量部署及重试均使用启动时的同一份策略，运行期间的调整只影响下次任务。
        int parallelLimit = ParallelLimit;
        bool stopAfterFailure = StopAfterFailure;
        int backupLimit = BackupRetentionLimit;
        var catalog = packages.ToDictionary(profile => profile.Id);
        var summary = targets.Select(t => t.Name + " · " + t.Host + " / " +
            string.Join(", ", PackageCatalog.ResolveIndexed(t, catalog).Select(p => p.EffectiveSettings(t).Unit)));
        if (!await dialogs.ConfirmAsync(Translate("确认批量部署", "Confirm batch deployment"),
            Translate($"将部署 {targets.Length} 台。搜索框仅定位，不改变项目范围。\n",
                $"Deploy to {targets.Length} targets? Search only locates servers and does not restrict the project scope.\n") +
            string.Join("\n", summary)))
            return;
        await using var c = new UiCancellation(lifetime.Token);
        if (batch != null || closing || !Reserve(targets, c.Token))
            return;
        batch = c;
        try
        {
            await using var cache = new BuildCache(c.Token);
            foreach (var group in targets.Chunk(parallelLimit))
            {
                if (c.IsCancellationRequested)
                    break;
                var results = await Task.WhenAll(group.Select(t => DeployReservedAsync(t, cache, backupLimit)));
                if (stopAfterFailure && results.Contains(false))
                {
                    Log(Translate("批次未全部完成，停止后续批次", "Batch incomplete. Subsequent batches stopped."), "Warn");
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
        try { await DeployReservedAsync(t, null, BackupRetentionLimit); }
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
            Log(blocked.Name + (blocked.State == "离线"
                ? Translate(" · 服务器离线，请重新连接后再部署。", " · Server offline. Reconnect before deploying.")
                : Translate(" · 目标忙、已变更或尚未确认，未启动本次部署", " · Busy, changed or unapproved target. Deployment was not started.")), "Warn", target: blocked);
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
    /// <returns>所有包完成部署时返回真。</returns>
    async Task<bool> DeployReservedAsync(Target target, BuildCache? cache, int backupLimit)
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
        return !token.IsCancellationRequested && await DeployAsync(target, cache, backupLimit, token);
    }

    /// <summary>
    /// 完成远程预检、本地构建、上传、服务注册和健康验证。
    /// </summary>
    /// <param name="t">当前操作的服务器。</param>
    /// <param name="cache">批次共享构建缓存，独立部署时为空。</param>
    /// <param name="backupLimit">同一批次各服务共用的备份保留数，零表示关闭清理。</param>
    /// <param name="parent">上层批次的取消令牌。</param>
    /// <returns>操作完成后返回是否成功。</returns>
    Task<bool> DeployAsync(Target t, BuildCache? cache, int backupLimit, CancellationToken parent) => RunOperationAsync(t, "部署中", async ct =>
    {
        var selected = PackageCatalog.Resolve(t, packages);
        await using var single = cache == null ? new BuildCache(ct) : null;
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
                name => deployingPackages[t.SessionId] = (name, null));
        }
        finally
        {
            deploymentUploads.Remove(t.SessionId);
            deployingPackages.Remove(t.SessionId);
        }
    }, "已部署", parent);
}
