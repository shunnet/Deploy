namespace Snet.Deploy;

/// <summary>发布单恢复入口、当前包的差异预览及中断后的人工确认。</summary>
internal sealed partial class MainWindowModel
{
    readonly ReleaseJournal releases = new();
    DeploymentMode releaseMode;
    IAsyncRelayCommand? releaseHistoryCommand;
    IAsyncRelayCommand? compareFilesCommand;
    IAsyncRelayCommand? inspectReleaseCommand;

    /// <summary>打开任务历史，只在用户选择后恢复未完成的部署包。</summary>
    public IAsyncRelayCommand ReleaseHistoryCommand => releaseHistoryCommand ??= new AsyncRelayCommand(() =>
        RunGuardedAsync(async () =>
        {
            if (await PickReleaseAsync(false) is { } plan)
                await BatchAsync(true, plan);
        }));

    /// <summary>显式构建当前包并只读比较，不在切换预检标签时自动构建。</summary>
    public IAsyncRelayCommand CompareFilesCommand => compareFilesCommand ??= new AsyncRelayCommand(() =>
        RunGuardedAsync(CompareFilesAsync));

    /// <summary>核对当前服务现场，仅在可恢复并得到明确确认后尝试恢复。</summary>
    public IAsyncRelayCommand InspectReleaseCommand => inspectReleaseCommand ??= new AsyncRelayCommand(() =>
        RunGuardedAsync(InspectReleaseAsync));

    /// <summary>冻结选中主机的原始顺序及生效服务参数，确认后不再扩大范围。</summary>
    /// <param name="targets">本轮部署的服务器。</param>
    /// <returns>有序发布单。</returns>
    ReleaseRun PlanRelease(Target[] targets)
    {
        var catalog = packages.ToDictionary(p => p.Id);
        var jobs = targets.SelectMany(t => PackageCatalog.ResolveIndexed(t, catalog).Select(p => ReleaseTask.Create(t, p)));
        return new ReleaseRun(Guid.NewGuid(), DateTimeOffset.UtcNow, releaseMode, jobs.ToArray());
    }

    /// <summary>后台检查中断记录，任何历史损坏都不会影响配置读取及工作台初始化。</summary>
    /// <returns>检查及通知任务，不进行任何网络操作。</returns>
    async Task NoticeReleaseHistoryAsync()
    {
        try
        {
            var (runs, invalid) = await releases.ReadAsync(lifetime.Token);
            if (closing) return;
            int pending = ReleaseBoardModel.Resumable(runs).Count;
            if (pending != 0) Log(App.Format("ReleasePendingFormat", pending), "Warn");
            if (invalid > 0) Log(App.Format("ReleaseUnreadableFormat", invalid), "Warn");
        }
        catch (OperationCanceledException) when (closing) { }
        catch (Exception error) { if (!closing) Log(error.Message, "Warn"); }
    }

    /// <summary>浏览最近任务。旧任务与后来的同一服务发布冲突时只允许查看。</summary>
    /// <param name="retry">只显示未完成任务。</param>
    /// <returns>用户明确要求继续的发布单；关闭或无操作时返回空。</returns>
    async Task<ReleaseRun?> PickReleaseAsync(bool retry)
    {
        if (closing || loading || saving || batch != null) return null;
        ReleaseRun[] runs;
        if (preview)
            runs = items.Count == 0 ? [] : [PlanRelease([items[0]])];
        else
        {
            var result = await releases.ReadAsync(lifetime.Token);
            if (closing) return null;
            if (result.Invalid != 0) Log(App.Format("ReleaseUnreadableFormat", result.Invalid), "Warn");
            runs = result.Runs;
        }
        var model = new ReleaseBoardModel(runs, retry, preview || readOnly || reservations.Count != 0);
        var window = new ReleaseBoard(model) { Owner = Application.Current.MainWindow };
        return window.ShowDialog() == true && model.CanResume ? model.Selected : null;
    }

    /// <summary>在弹出构建确认或启动检查前复核当前行，避免自动预检或发布已占用该机。</summary>
    /// <returns>当前已连接且空闲的服务器。互斥操作启动时仍会再次检查。</returns>
    Target? ReleaseCheckTarget()
    {
        if (closing || Current is not { } host || !HasConnection(host)) return null;
        if (SelectedRow?.CanCheckRelease == true) return host;
        Log(host.Name + " · " + App.Translate("ServersBusyWaitTheseTasksFinish"), "Warn", host);
        return null;
    }

    /// <summary>仅对用户当前选定的包生成快照，保留现有连接、工作台与预检报告。</summary>
    /// <returns>比较并显示预览的任务。</returns>
    async Task CompareFilesAsync()
    {
        if (ReleaseCheckTarget() is not { } host) return;
        if (preview)
        {
            new ReleaseBoard(new ReleaseBoardModel(host.Unit, new DeploymentDiff([
                new("Monitor.dll", DeploymentDiffKind.Changed, 20480),
                new("appsettings.Production.json", DeploymentDiffKind.Preserved, 128),
                new("models/data.onnx", DeploymentDiffKind.Unchanged, 1048576),
                new("old.dll", DeploymentDiffKind.Obsolete, 512)], 1048800, 17000))) { Owner = Application.Current.MainWindow }.ShowDialog();
            return;
        }
        if (!Writable() || !host.Approved) return;
        host.RequireVerifiedConnection();
        var target = host with { };
        if (!target.IsZip && !await dialogs.ConfirmAsync(App.Translate("ReleasePreview"),
            App.Format("ReleaseBuildFormat", target.Source, target.Host, target.Unit))) return;
        if (!ReferenceEquals(Current, host) || host.ActivePackageId != target.ActivePackageId || !HasConnection(host)) return;
        DeploymentDiff? diff = null;
        bool success = await RunOperationAsync(host, TargetState.Comparing, async ct =>
        {
            await using var remote = new Remote(target);
            await remote.DetectAsync(ct);
            await using var cache = new BuildCache(ct);
            var file = await cache.GetPackageAsync(target);
            diff = await remote.PreviewAsync(file, ct);
            return diff.Summary;
        }, host.State);
        if (success && !closing && diff != null && ReferenceEquals(Current, host) && host.ActivePackageId == target.ActivePackageId)
            new ReleaseBoard(new ReleaseBoardModel(target.Host + " · " + target.Unit, diff)) { Owner = Application.Current.MainWindow }.ShowDialog();
    }

    /// <summary>连接时只读核对每个已关联服务。不会因单个旧服务不兼容而断开连接。</summary>
    /// <param name="host">已认证的服务器。</param>
    /// <param name="remote">已打开的 SSH 连接。</param>
    /// <param name="token">连接任务的取消令牌。</param>
    /// <returns>逐包核对任务。</returns>
    async Task CheckInterruptionsAsync(Target host, Remote remote, CancellationToken token)
    {
        foreach (var profile in PackageCatalog.Resolve(host, packages))
        {
            token.ThrowIfCancellationRequested();
            try
            {
                var result = await ReleaseInspection.ReadAsync(profile.Bind(host), remote, token);
                if (result.State != "clean")
                    Log(host.Name + " · " + profile.Name + " · " + App.Translate("ReleaseCheckRecovery") + " " + result.Detail, "Warn", host);
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                Log(host.Name + " · " + profile.Name + " · " + error.Message, "Warn", host);
                break;
            }
        }
    }

    /// <summary>先展示事务与恢复影响。无凭证、锁忙或需要人工核查时不发出任何写请求。</summary>
    /// <returns>核对、可选恢复及恢复后再核验任务。</returns>
    async Task InspectReleaseAsync()
    {
        if (ReleaseCheckTarget() is not { } host || !Writable()) return;
        host.RequireVerifiedConnection();
        var target = host with { };
        await RunOperationAsync(host, TargetState.InspectingRelease, async ct =>
        {
            await using var remote = new Remote(target);
            var result = await ReleaseInspection.ReadAsync(target, remote, ct);
            ct.ThrowIfCancellationRequested();
            string detail = $"{target.Name} · {target.Host} · {target.Unit}\n{target.Folder}\n{result.Detail}";
            if (result.State == "clean")
                return App.Translate("RecoveryClear") + "\n" + detail;
            if (result.State != "pending")
                throw new InvalidOperationException(App.Translate("RecoveryManual") + "\n" + detail);
            if (!ReferenceEquals(Current, host) || !VersionsVisible || !await dialogs.ConfirmAsync(App.Translate("RecoveryCheck"),
                detail + $"\n{result.Pending:N}\n" + App.Translate("RecoveryConfirm")))
                return App.Translate("RecoveryUnchanged");
            ct.ThrowIfCancellationRequested();
            if (!ReferenceEquals(Current, host) || !VersionsVisible)
                return App.Translate("RecoveryUnchanged");
            // 继续持有同一把服务器任务锁。只有确认后才切换到写入状态并暂停版本读取。
            host.State = TargetState.Restoring;
            PauseVersionRead();
            UpdateRow(host);
            var after = await result.RecoverAsync(target, remote, ct);
            if (after.State != "clean") throw new InvalidOperationException(App.Translate("RecoveryManual") + " " + after.Detail);
            return App.Translate("RecoveryFinished") + "\n" + after.Detail;
        });
    }
}
