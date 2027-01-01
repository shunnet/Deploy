namespace Snet.Deploy;

/// <summary>
/// 部署控制台，维护目标选择、批处理与资源采样的生命周期。
/// </summary>
internal sealed partial class MainWindowModel
{
    UiCancellation? batch;
    readonly DeploymentReservations reservations = new();
    readonly Dictionary<Target, TaskCompletionSource> completion = new(ReferenceEqualityComparer.Instance);

    /// <summary>只能由发布操作接管只读预检或实时查看，不能抢占正在写入的任务。</summary>
    /// <param name="target">准备预约的目标主机。</param>
    /// <returns>可开始部署或接管只读任务时返回真。</returns>
    internal bool CanDeploy(Target target) => !saving && target.State != TargetState.Offline && !reservations.Contains(target) &&
        (!active.ContainsKey(target) || target.State == TargetState.Checking || watching.Contains(target));

    /// <summary>正在执行任务或已进入队列时，提供单机停止入口。</summary>
    /// <param name="target">正在查询状态的主机。</param>
    /// <returns>执行中或等待部署时返回真。</returns>
    internal bool IsBusy(Target target) => reservations.Contains(target) || active.ContainsKey(target);

    readonly HashSet<Target> watching = new(ReferenceEqualityComparer.Instance);

    /// <summary>取消状态和日志订阅，保留部署及其他管理任务。</summary>
    void StopWatching()
    {
        foreach (var server in watching.ToArray())
            StopWatching(server);
    }

    /// <summary>只结束当前订阅，不影响该主机在部署队列中的预约。</summary>
    /// <param name="server">当前订阅所属主机。</param>
    void StopWatching(Target server)
    {
        if (watching.Contains(server))
            UiCancellation.Request(active.GetValueOrDefault(server));
    }


    /// <summary>在当前服务器即将切换版本时清除旧版本读数，完成后重新查询。</summary>
    void PauseVersionRead()
    {
        CancelVersionRead();
        SetVersionNotice(static () => App.Translate("ReleasesWillLoadWhenOperationFinishes"));
    }

    /// <summary>
    /// 对单台服务器互斥执行操作，处理取消、异常与界面状态恢复。
    /// </summary>
    /// <param name="t">当前操作的服务器。</param>
    /// <param name="state">任务执行期间的状态。</param>
    /// <param name="run">接收取消令牌并返回日志的操作。</param>
    /// <param name="ok">成功后的状态。</param>
    /// <param name="parent">上层批次的取消令牌。</param>
    /// <returns>操作完成后返回是否成功。</returns>
    async Task<bool> RunOperationAsync(Target t, TargetState state, Func<CancellationToken, Task<string>> run, TargetState ok = TargetState.Completed, CancellationToken parent = default)
    {
        if (!Writable() || closing || !items.Any(x => ReferenceEquals(x, t)))
            return false;
        if (state != TargetState.Connecting && t.State == TargetState.Offline)
        {
            Log(t.Name + App.Translate("SSHDisconnectedReconnectFirst"), "Warn", t);
            return false;
        }
        if (active.ContainsKey(t) || state != TargetState.Deploying && (saving || reservations.Contains(t)))
        {
            Log(t.Name + App.Translate("AnotherTaskProgressTryAgainLater"), "Warn", target: t);
            return false;
        }
        if (!t.Approved)
        {
            Log(t.Name + App.Translate("ReviewSaveImportedSettingsFirst"), target: t);
            return false;
        }
        await using var linked = new UiCancellation(lifetime.Token, parent);
        active.Add(t, linked);
        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        completion.Add(t, finished);
        var previousState = t.State;
        // Netplan 试运行会短暂中断 SSH，由独立的复核及回滚流程确认结果。
        if (state is TargetState.Connecting or TargetState.ConfiguringNetwork)
            StopHeartbeat(t);
        t.State = state;
        bool gainedConnection = false;
        bool affectsReleases = state is TargetState.Connecting or TargetState.Deploying or TargetState.Restoring;
        if (affectsReleases && ReferenceEquals(Current, t) && Tab == 4)
            PauseVersionRead();
        if (state == TargetState.Connecting)
        {
            CancelSnapshot(t);
            t.Snapshot = null;
            t.SshVerified = false;
            t.Preflight = default;
            if (ReferenceEquals(Current, t) && MonitorVisible)
                ResetMonitor(static () => App.Translate("ConnectingSSH"));
        }
        if (state == TargetState.Checking)
            t.Preflight = new(PreflightState.Checking);
        if (ReferenceEquals(Current, t))
            NotifyDetails();
        if (state == TargetState.Deploying)
        {
            t.LastDeployment = DeploymentOutcome.Running;
            t.LastDeploymentError = "";
            Advance(t, 1);
        }
        UpdateRow(t);
        var prefix = state is TargetState.Deploying or TargetState.Checking ? DeploymentLog.Server(t.Name) : t.Name + " · ";
        Log(prefix + state.Text(t.UserService), state == TargetState.Deploying ? "Deploy" : state == TargetState.Connecting ? "SSH" : "Info", target: t);
        try
        {
            linked.Token.ThrowIfCancellationRequested();
            var result = await run(linked.Token);
            linked.Token.ThrowIfCancellationRequested();
            if (state == TargetState.Deploying)
            {
                t.LastDeployment = DeploymentOutcome.Succeeded;
                Advance(t, 5);
            }
            // 只读核对无中断或拒绝恢复时，保留原来的连接和操作结果。
            t.State = state == TargetState.InspectingRelease && t.State == TargetState.InspectingRelease ? previousState : ok;
            // 已信任的服务器也可能先通过服务菜单完成本次登录，当前页同样需要初始化。
            gainedConnection = !t.SshVerified && heartbeats.ContainsKey(t.SessionId);
            if (ok is TargetState.Connected or TargetState.Deployed or TargetState.Ready || gainedConnection)
            {
                t.SshVerified = true;
                StartHeartbeat(t);
                if (!closing && ReferenceEquals(Current, t) && MonitorVisible && !MonitorPaused && monitoring == null)
                    _ = RunGuardedAsync(() => MonitorAsync(t));
            }
            if (state != TargetState.Checking)
                Log(prefix + result, target: t);
            if (state == TargetState.Deploying)
                QueueTrayNotice(t, TrayNoticeKind.DeploymentSuccess);
            if (previousState == TargetState.Offline && HasConnection(t))
                QueueTrayNotice(t, TrayNoticeKind.Reconnect);
            return true;
        }
        catch (Exception e)
        {
            // 断线已抢先更新了服务器、任务和队列，晚到的取消或失败不能将它改回旧状态。
            if (t.State == TargetState.Offline)
                return false;
            if (t.State == TargetState.InspectingRelease && linked.IsCancellationRequested)
            {
                t.State = previousState;
                Log(prefix + App.Translate("RecoveryUnchanged"), "Warn", t);
                return false;
            }
            t.State = previousState == TargetState.Offline ? TargetState.Offline :
                linked.IsCancellationRequested ? TargetState.Cancelled :
                state == TargetState.Deploying ? TargetState.DeploymentFailed : TargetState.Failed;
            if (state == TargetState.Connecting && !closing && ReferenceEquals(Current, t) && MonitorVisible)
                ResetMonitor(linked.IsCancellationRequested ? static () => App.Translate("连接已取消") : static () => App.Translate("SSHTestFailed"),
                    static () => App.Translate("CheckLogRetry"));
            if (watching.Contains(t) && linked.IsCancellationRequested)
            {
                t.State = previousState;
                Log(t.Name + App.Translate("StoppedWatchingServiceUnchanged"), target: t);
                return false;
            }
            var detail = linked.IsCancellationRequested ? App.Translate("StopRequestedVerifyRemoteStatus") : e.Message;
            if (state == TargetState.Checking)
            {
                if (linked.IsCancellationRequested)
                    t.Preflight = new(PreflightState.Cancelled);
                else if (t.Preflight.State == PreflightState.Checking)
                    t.Report = detail;
                if (reservations.Contains(t) && linked.IsCancellationRequested)
                {
                    t.State = previousState;
                    return false;
                }
            }
            if (state == TargetState.Deploying)
            {
                t.LastDeployment = linked.IsCancellationRequested ? DeploymentOutcome.Cancelled : DeploymentOutcome.Failed;
                t.LastDeploymentError = detail;
                Advance(t, t.Stage, true);
                if (!linked.IsCancellationRequested)
                    QueueTrayNotice(t, TrayNoticeKind.DeploymentFailure);
            }
            Log(prefix + detail, linked.IsCancellationRequested ? "Warn" : "Error", target: t);
            return false;
        }
        finally
        {
            if (watching.Remove(t) && !closing)
                UpdateWatching();
            active.Remove(t);
            completion.Remove(t);
            finished.TrySetResult();
            if (!closing)
            {
                if (!t.SshVerified)
                    StopHeartbeat(t);
                else if (state == TargetState.ConfiguringNetwork)
                    StartHeartbeat(t);
                UpdateRow(t);
                if (ReferenceEquals(Current, t))
                {
                    bool queued = ReferenceEquals(pendingPreflight, t);
                    if (queued)
                        pendingPreflight = null;
                    NotifyDetails();
                    if (gainedConnection || state is TargetState.Connecting or TargetState.Deploying or TargetState.Checking || FilesVisible && Files == null)
                        ResumeServerTools();
                    if (ReportVisible && (queued || !linked.IsCancellationRequested &&
                        (gainedConnection || state == TargetState.Connecting || state == TargetState.Deploying && t.LastDeployment == DeploymentOutcome.Succeeded)))
                        StartPreflight(t);
                    if (VersionsVisible && (gainedConnection || affectsReleases || state == TargetState.InspectingRelease ||
                        state == TargetState.Checking && VersionText.Length == 0))
                        _ = LoadVersionsAsync(t);
                    if (InfoVisible && (state == TargetState.Deploying || gainedConnection && state != TargetState.Connecting) && t.Snapshot == null)
                        _ = RefreshSnapshotAsync();
                }
            }
        }
    }

    /// <summary>
    /// 请求取消单台服务器上正在执行的操作。
    /// </summary>
    /// <param name="t">当前操作的服务器。</param>
    internal void Stop(Target t)
    {
        if (ReferenceEquals(pendingPreflight, t))
        {
            pendingPreflight = null;
            NotifyPreflight();
        }
        // 先取消正在工作的子令牌，避免随后同步取消预约时在界面线程中关闭 SSH 通道。
        UiCancellation.Request(active.GetValueOrDefault(t));
        reservations.Cancel(t);
    }

    /// <summary>
    /// 取消当前批次和所有已启动的单机任务。
    /// </summary>
    void StopAll()
    {
        pendingPreflight = null;
        NotifyPreflight();
        foreach (var source in active.Values.ToArray())
            UiCancellation.Request(source);
        reservations.CancelAll();
        UiCancellation.Request(batch);
    }

    /// <summary>
    /// 首次连接时要求用户确认指纹，再读取主机系统和架构。
    /// </summary>
    /// <param name="t">当前操作的服务器。</param>
    /// <returns>主机验证、运行时检测和系统快照任务。</returns>
    internal Task TestAsync(Target t) => RunGuardedAsync(() => RunOperationAsync(t, TargetState.Connecting, async ct =>
    {
        t.Validate();
        if (t.Pin == "")
        {
            await using var probe = new Remote(t);
            var hash = await probe.ProbeAsync(ct);
            ct.ThrowIfCancellationRequested();
            if (!await dialogs.ConfirmAsync(App.Translate("VerifySSHHostKey"), t.HostKeyPrompt(hash)))
                throw new Exception(App.Translate("未信任主机"));
            ct.ThrowIfCancellationRequested();
            await SaveAsync(items.Select(item => ReferenceEquals(item, t) ? t with { Pin = hash } : item).ToList(), packages);
            t.Pin = hash;
        }
        await using var r = new Remote(t);
        var runtime = await EnsureRuntimeAsync(t, r, ct, false, true);
        await ReadSnapshotAsync(t, r, ct);
        await CheckInterruptionsAsync(t, r, ct);
        return App.Format("SshConnectionFormat", t.Arch, runtime);
    }, TargetState.Connected));

    readonly SemaphoreSlim installationGate = new(1, 1);
    readonly Dictionary<Guid, string> installationStages = [];

    /// <summary>按会话标识更新安装步骤，切换服务器后继续写入原主机的日志。</summary>
    /// <param name="target">本次安装对应的服务器或部署包绑定副本。</param>
    /// <param name="stage">已本地化的进度，空字符串表示清除临时状态。</param>
    internal void ReportInstallation(Target target, string stage)
    {
        if (stage.Length == 0)
            installationStages.Remove(target.SessionId);
        else if (!closing && target.State != TargetState.Offline)
        {
            installationStages[target.SessionId] = stage;
            Log(target.Name + " · " + stage, "Install", target);
        }
        if (!closing && Current?.SessionId == target.SessionId)
            NotifyConnection();
    }

    /// <summary>自动匹配架构及运行时，批量任务逐台确认安装，拒绝时仍允许 SSH 测试成功。</summary>
    /// <param name="target">需要检查运行环境的发布目标。</param>
    /// <param name="remote">已绑定主机的命令客户端。</param>
    /// <param name="token">连接或安装的取消令牌。</param>
    /// <param name="web">是否要求 ASP.NET Core 运行时。</param>
    /// <param name="connectionOnly">仅测试连接时允许用户跳过安装。</param>
    /// <returns>环境探测结果或缺少的依赖说明。</returns>
    async Task<string> EnsureRuntimeAsync(Target target, Remote remote, CancellationToken token, bool web = false, bool connectionOnly = false)
    {
        var found = await remote.DetectAsync(token);
        token.ThrowIfCancellationRequested();
        // 运行时检测已完成 SSH 认证。按会话找到原记录，避免把包副本作为独立服务器监听。
        if (active.Keys.FirstOrDefault(server => server.SessionId == target.SessionId) is { } server)
            StartHeartbeat(server);
        if (found.Missing(target.Net, web) != "")
        {
            bool entered = false;
            try
            {
                if (installationGate.CurrentCount == 0)
                    ReportInstallation(target, App.Translate("WaitingAnotherServerSDependencyInstallation"));
                await installationGate.WaitAsync(token);
                entered = true;
                if (installationStages.ContainsKey(target.SessionId))
                    ReportInstallation(target, App.Translate("正在重新检测依赖"));
                found = await remote.DetectAsync(token);
                if (found.Missing(target.Net, web) != "")
                {
                    string package = found.Missing(target.Net, web);
                    var installHint = package.Contains("dotnet-sdk-") ? App.Translate("DownloadOfficialScriptFromDotNet") +
                        $"\nsudo ./dotnet-install.sh --version latest --install-dir /usr/share/dotnet --channel {target.Net}.0" : "";
                    if (!await dialogs.ConfirmAsync(App.Translate("InstallMissingDependencies"),
                        App.Format("MissingDependenciesUseSudoInstallSystemFormat", target.Name, target.Host, package, installHint)))
                    {
                        var message = App.Format("DependencyMissingFormat", package);
                        if (connectionOnly)
                            return message;
                        throw new InvalidOperationException(message);
                    }
                    token.ThrowIfCancellationRequested();
                    var watch = System.Diagnostics.Stopwatch.StartNew();
                    await RuntimeInstallProgress.WatchAsync(
                        progress => remote.InstallRuntimeAsync(found, web, token, progress),
                        App.Format("InstallingDependencyFormat", package),
                        stage => ReportInstallation(target, stage), token);
                    ReportInstallation(target, App.Translate("正在复检运行时和系统依赖"));
                    found = await remote.DetectAsync(token);
                    token.ThrowIfCancellationRequested();
                    if (found.Missing(target.Net, web) is { Length: > 0 } missing)
                        throw new InvalidOperationException(App.Format("StillMissingAfterInstallationFormat", missing));
                    var seconds = watch.Elapsed.TotalSeconds;
                    Log(target.Name + App.Format("InstalledVerifiedSFormat", package, seconds), "Info", target);
                }
            }
            finally
            {
                if (entered)
                    installationGate.Release();
                ReportInstallation(target, "");
            }
        }
        return (found.Web ? ".NET + ASP.NET Core " : ".NET ") + target.Net + ".0";
    }

    Target? pendingPreflight;

    /// <summary>上一次保存或发布已结束时，只恢复当前页仍需等待的预检。</summary>
    void ResumePreflight()
    {
        if (saving || pendingPreflight is not { } pending || IsBusy(pending))
            return;
        pendingPreflight = null;
        StartPreflight(pending);
        NotifyPreflight();
    }

    /// <summary>进入预检页或连接完成时仅检查当前目标，正在执行的预检不重复排队。</summary>
    /// <param name="target">当前可见的已连接目标。</param>
    void StartPreflight(Target target)
    {
        if (closing || !ReportVisible || !ReferenceEquals(Current, target))
            return;
        if (saving || IsBusy(target))
        {
            if (target.State != TargetState.Checking)
            {
                pendingPreflight = target;
                NotifyPreflight();
            }
            return;
        }
        if (preview)
        {
            target.CheckResults = PackageCatalog.Resolve(target, packages).Select(profile =>
                new PreflightResult(profile.Name, profile.EffectiveSettings(target).Unit, profile.Settings.IsZip, false, $".NET {profile.Settings.Net}.0")).ToArray();
            NotifyPreflight();
            return;
        }
        _ = RunGuardedAsync(() => RunOperationAsync(target, TargetState.Checking, ct => CheckPackagesAsync(target, ct), TargetState.Ready));
    }

    /// <summary>按包执行预检，SSH 失效时停止后续检查，其他错误保留在报告中。</summary>
    /// <param name="t">待验证所有关联包的服务器。</param>
    /// <param name="ct">预检任务的取消令牌。</param>
    /// <returns>逐包检查结果。</returns>
    async Task<string> CheckPackagesAsync(Target t, CancellationToken ct)
    {
        var checks = new List<PreflightResult>();
        bool failed = false;
        foreach (var profile in PackageCatalog.Resolve(t, packages))
        {
            ct.ThrowIfCancellationRequested();
            var target = profile.Bind(t);
            var context = new DeploymentLog(t.Name, profile.Name);
            string framework = "";
            await using var remote = new Remote(target);
            bool connecting = false;
            try
            {
                var web = await Task.Run(() => SourceInfo.CheckPrerequisites(target), ct);
                connecting = true;
                // 自动预检只读取依赖，不能在用户发起部署时中断正在执行的安装。
                var runtime = await remote.DetectAsync(ct);
                t.Arch = target.Arch;
                if (runtime.Missing(target.Net, web) is { Length: > 0 } missing)
                    throw new InvalidOperationException(App.Format("MissingDependenciesDeploymentWillPromptInstallationFormat", missing));
                framework = (runtime.Web ? ".NET + ASP.NET Core " : ".NET ") + target.Net + ".0";
                var result = await remote.ApplyAsync("check", Guid.NewGuid().ToString("N"), ct);
                ct.ThrowIfCancellationRequested();
                checks.Add(new(profile.Name, target.Unit, target.IsZip, true, framework, result));
                Log(context.Format(App.Translate("预检通过")), target: t);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                ct.ThrowIfCancellationRequested();
                failed = true;
                checks.Add(new(profile.Name, target.Unit, target.IsZip, connecting, framework, Error: e.Message));
                Log(context.Format(App.Format("PreflightFailedFormat", e.Message)), "Error", t);
                if (connecting && !remote.IsConnected)
                {
                    if (!IsolatedReadFailure(t))
                        MarkDisconnected(t);
                    break;
                }
            }
        }
        ct.ThrowIfCancellationRequested();
        t.CheckResults = checks;
        if (failed)
            throw new InvalidOperationException(t.SshVerified
                ? App.Translate("PreflightFailedSeePreflightDetails")
                : App.Translate("SSHDisconnectedCheckActivityLogReconnect"));
        return t.Report;
    }
}
