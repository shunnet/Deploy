using System.Diagnostics;

namespace Snet.Deploy;

/// <summary>运维执行与调度，每台服务器内部串行，不向交互终端输入命令。</summary>
internal sealed partial class MaintenanceEngine
{
    /// <summary>仅供离线模式注入延迟、超时或失败，不允许接入真实执行分支。</summary>
    internal Func<MaintenanceStep, CancellationToken, Task<string>>? Simulation { get; init; }

    /// <summary>只读解析运行版本。准备阶段不发出任何用户命令或服务操作。</summary>
    /// <param name="steps">按勾选目标展开的步骤。</param>
    /// <param name="options">控制读取并发数和单机超时。</param>
    /// <param name="token">窗口取消令牌。</param>
    /// <returns>展示给用户确认的最终清单。</returns>
    internal async Task<IReadOnlyList<MaintenanceStep>> PrepareAsync(IReadOnlyList<MaintenanceStep> steps,
        MaintenanceOptions options, CancellationToken token)
    {
        Validate(options);
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(token, lifetime);
        cancel.Token.ThrowIfCancellationRequested();
        var prepared = steps.ToArray();
        var indices = Enumerable.Range(0, prepared.Length).Where(i =>
            prepared[i].SkipReason == "" && prepared[i].Template?.RequiresVersion == true).ToArray();
        if (indices.Length == 0)
            return steps;
        var parallel = new ParallelOptions { MaxDegreeOfParallelism = options.Concurrency, CancellationToken = cancel.Token };
        await Parallel.ForEachAsync(indices, parallel, async (index, ct) =>
        {
            var step = prepared[index];
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(options.TimeoutSeconds));
            try
            {
                string version;
                if (Preview)
                    version = "1.4.2";
                else
                {
                    step.Target.RequireVerifiedConnection();
                    await using var remote = new Remote(step.Target);
                    version = await MaintenanceCommands.VersionAsync(remote, step.Target, options.TimeoutSeconds, timeout.Token);
                }
                string text = QuickTemplate.TerminalLine(step.Template!, step.Target, step.PackageName, version);
                prepared[index] = step with { Command = text, Version = version };
            }
            catch (Exception) when (!ct.IsCancellationRequested)
            {
                prepared[index] = step with { SkipReason = Translate("无法确认线上版本", "Cannot verify the current release") };
            }
        });
        return prepared;
    }

    /// <summary>比较运行会话和预览时的端点，拒绝已替换或已经掉线的主机。</summary>
    /// <param name="step">已审核的步骤。</param>
    /// <returns>跳过原因或空字符串。</returns>
    string CheckIdentity(MaintenanceStep step)
    {
        var host = step.Host;
        var target = step.Target;
        if (!ReferenceEquals(servers.GetValueOrDefault(target.SessionId), host) ||
            !host.SameHost(target) || host.User != target.User || host.Pin != target.Pin ||
            host.State == "离线" || !host.SshVerified || !Preview && !host.Approved ||
            step.PackageName != "" && (!host.PackageIds.Contains(target.ActivePackageId) ||
            !profiles.TryGetValue(target.ActivePackageId, out var profile) ||
            profile.EffectiveSettings(host) != profile.EffectiveSettings(target)))
            return Translate("服务器、关联或连接已变化，请重新核对。", "Server, assignment or connection changed. Review again.");
        return "";
    }

    /// <summary>逐批预约设备。写入操作只有在显式确认后才启动，结果未知时强制停止后续批次。</summary>
    /// <param name="steps">用户核对的最终清单，重试只传上次失败项。</param>
    /// <param name="options">本次固定参数。</param>
    /// <param name="progress">每个步骤只报告一次终态。</param>
    /// <param name="token">停止运维或关闭窗口的令牌。</param>
    /// <param name="confirmed">用户已确认具体目标与写入内容。</param>
    /// <returns>全部完成、取消或按失败策略停止后的任务。</returns>
    internal async Task RunAsync(IReadOnlyList<MaintenanceStep> steps, MaintenanceOptions options,
        IProgress<MaintenanceResult> progress, CancellationToken token, bool confirmed = false)
    {
        Validate(options);
        if (steps.Any(step => step.SkipReason == "" && (step.Command.Length == 0 ||
            step.RequiresConfirmation && !confirmed || !options.Tasks.Contains(step.Task))))
            throw new InvalidDataException(Translate("请先预览并确认目标和完整命令。", "Review and confirm the targets and commands first."));
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(lifetime, token);
        var groups = new List<MaintenanceStep[]>();
        var ready = new List<MaintenanceStep>();
        foreach (var step in steps)
        {
            var skip = step.SkipReason != "" ? step.SkipReason : CheckIdentity(step);
            if (skip == "")
                skip = Blocked(step.Host);
            if (skip == "")
                ready.Add(step);
            else
                progress.Report(new(step, "skipped", skip, TimeSpan.Zero));
        }
        foreach (var group in ready.GroupBy(step => step.Host.SessionId))
            groups.Add(group.ToArray());
        var targets = groups.Select(group => group[0].Host).ToArray();
        if (reservations.Reserve(targets, busy, cancel.Token) != null)
            throw new InvalidOperationException(Translate("服务器忙，请重新预览。", "Server busy. Preview again."));
        try
        {
            var stop = false;
            var writes = ready.Any(step => step.RequiresConfirmation);
            int limit = Math.Min(196608, 16 * 1024 * 1024 / Math.Max(ready.Count, 1));
            var offset = 0;
            while (offset < groups.Count && !stop && !cancel.IsCancellationRequested)
            {
                int count = Math.Min(options.Concurrency, groups.Count - offset);
                var jobs = groups.GetRange(offset, count).Select(group =>
                    RunHostAsync(group, options, progress, limit, reservations.Token(group[0].Host)));
                var states = await Task.WhenAll(jobs);
                offset += count;
                stop = !cancel.IsCancellationRequested && states.Any(status => status == "unknown" || status == "failed" && options.StopOnFailure);
                if (writes && !stop && offset < groups.Count && options.IntervalSeconds > 0)
                {
                    try { await Task.Delay(TimeSpan.FromSeconds(options.IntervalSeconds), cancel.Token); }
                    catch (OperationCanceledException) when (cancel.IsCancellationRequested) { break; }
                }
            }
            foreach (var pending in groups.Skip(offset).SelectMany(group => group))
                progress.Report(new(pending, stop ? "skipped" : "canceled",
                    stop ? Translate("前一批异常，未执行", "Stopped after the previous batch") : Translate("已取消", "Cancelled"), TimeSpan.Zero));
        }
        finally { reservations.Release(targets); }
    }

    /// <summary>同机多个只读任务复用专用 SSH 连接。失败或超时不会重发命令。</summary>
    /// <param name="group">同一台服务器的步骤。</param>
    /// <param name="options">执行选项。</param>
    /// <param name="progress">终态接收方。</param>
    /// <param name="limit">单项结果最大字符数。</param>
    /// <param name="token">单台停止、掉线或整个任务中止。</param>
    /// <returns>最严重的结果状态。</returns>
    async Task<string> RunHostAsync(MaintenanceStep[] group, MaintenanceOptions options, IProgress<MaintenanceResult> progress,
        int limit, CancellationToken token)
    {
        await using var remote = Preview ? null : new Remote(group[0].Target);
        var overall = "success";
        foreach (var step in group)
        {
            var reason = CheckIdentity(step);
            if (reason != "" || token.IsCancellationRequested)
            {
                progress.Report(new(step, "canceled", reason == "" ? Translate("已取消", "Cancelled") : reason, TimeSpan.Zero));
                if (overall == "success")
                    overall = "failed";
                continue;
            }
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(options.TimeoutSeconds));
            var watch = Stopwatch.StartNew();
            string state = "success";
            MaintenanceVersion? release = null;
            string output;
            try
            {
                if (Preview)
                    output = Simulation == null ? Translate("离线演示 · 未连接设备", "Offline preview · No connection") + " · " +
                        Label(step.Task) : await Simulation(step, timeout.Token);
                else
                {
                    step.Target.RequireVerifiedConnection();
                    if (step.Task == MaintenanceTask.Versions)
                    {
                        release = await MaintenanceCommands.VersionsAsync(remote!, step.Target, options.TimeoutSeconds, timeout.Token);
                        output = $"{release.Current.Description}\n{release.Previous.Description}\n" +
                            $"{step.Target.Entry} · SHA256 {(release.Digest == "" ? "—" : release.Digest)}";
                    }
                    else
                        output = await MaintenanceCommands.ExecuteAsync(remote!, step, options, timeout.Token);
                }
                timeout.Token.ThrowIfCancellationRequested();
            }
            catch (Exception error)
            {
                var interrupted = timeout.IsCancellationRequested || error is OperationCanceledException || SshHeartbeat.IsTransient(error);
                if (interrupted && step.RequiresConfirmation)
                {
                    state = "unknown";
                    output = Translate("结果未知，请先核对远端状态，不会自动重试。", "Outcome unknown. Check remote state before any retry.");
                }
                else if (token.IsCancellationRequested)
                {
                    state = "canceled";
                    output = Translate("已取消", "Cancelled");
                }
                else
                {
                    state = "failed";
                    output = timeout.IsCancellationRequested ? Translate("任务超时", "Timed out") : error.Message;
                }
                overall = state == "unknown" ? state : "failed";
            }
            output = output.Length < 4096 ? MaintenanceReport.Redact(step.Target, output, limit)
                : await Task.Run(() => MaintenanceReport.Redact(step.Target, output, limit));
            progress.Report(new(step, state, output, watch.Elapsed) { Release = release });
        }
        return overall;
    }
}
