namespace Snet.Deploy;

/// <summary>
/// 部署控制台，维护目标选择、批处理与资源采样的生命周期。
/// </summary>
internal sealed partial class MainWindowModel
{
    CancellationTokenSource? batch;
    readonly HashSet<Target> watching = new(ReferenceEqualityComparer.Instance);

    /// <summary>取消状态和日志订阅，保留部署及其他管理任务。</summary>
    void StopWatching()
    {
        foreach (var server in watching.ToArray())
            Stop(server);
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
    async Task<bool> RunOperationAsync(Target t, string state, Func<CancellationToken, Task<string>> run, string ok = "已完成", CancellationToken parent = default)
    {
        if (!Writable() || closing || active.ContainsKey(t) || !items.Any(x => ReferenceEquals(x, t)))
            return false;
        if (!t.Approved)
        {
            Log(t.Name + Translate(" 请先编辑并保存，确认导入配置", " Review and save imported settings first"));
            return false;
        }
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token, parent);
        active.Add(t, linked);
        string previousState = t.State;
        t.State = state;
        bool affectsReleases = state is "连接中" or "部署中" or "回滚中";
        if (affectsReleases && ReferenceEquals(Current, t) && Tab == 4)
        {
            CancelVersionRead();
            VersionText = Translate("操作结束后自动读取版本记录…", "Releases will load when this operation finishes…");
        }
        if (state == "连接中")
        {
            CancelSnapshot(t);
            t.Snapshot = null;
            t.SshVerified = false;
            t.Report = "尚未检查";
            if (ReferenceEquals(Current, t) && MonitorVisible)
                ResetMonitor(Translate("正在连接 SSH…", "Connecting to SSH…"));
        }
        if (state == "预检中")
            t.Report = state;
        if (ReferenceEquals(Current, t))
            NotifyDetails();
        if (state == "部署中")
            Advance(t, 1);
        UpdateRow(t);
        Log(t.Name + " · " + Display(state), state == "部署中" ? "Deploy" : state == "连接中" ? "SSH" : "Info");
        try
        {
            linked.Token.ThrowIfCancellationRequested();
            var result = await run(linked.Token);
            linked.Token.ThrowIfCancellationRequested();
            if (state == "部署中")
                Advance(t, 5);
            t.State = ok;
            if (ok is "已连接" or "已部署" or "预检通过")
            {
                t.SshVerified = true;
                if (!closing && ReferenceEquals(Current, t) && MonitorVisible && monitoring == null)
                    _ = RunGuardedAsync(() => MonitorAsync(t));
            }
            Log(t.Name + " · " + result);
            return true;
        }
        catch (Exception e)
        {
            t.State = linked.IsCancellationRequested ? "已取消" : state == "部署中" ? "部署失败" : "操作失败";
            if (state == "连接中" && !closing && ReferenceEquals(Current, t) && MonitorVisible)
                ResetMonitor(linked.IsCancellationRequested ? Translate("连接已取消", "Connection cancelled") : Translate("SSH 测试失败", "SSH test failed"),
                    Translate("请查看运行日志并重新测试连接。", "Check the log and retry."));
            if (watching.Contains(t) && linked.IsCancellationRequested)
            {
                t.State = previousState;
                Log(t.Name + Translate(" · 已停止实时查看，服务未停止", " · Stopped watching. Service unchanged."));
                return false;
            }
            t.Report = linked.IsCancellationRequested ? Translate("已请求停止，请核实远端状态", "Stop requested. Verify remote status.") : e.Message;
            if (state == "部署中")
                Advance(t, t.Stage, true);
            Log(t.Name + " · " + t.Report, linked.IsCancellationRequested ? "Warn" : "Error");
            return false;
        }
        finally
        {
            if (watching.Remove(t) && !closing)
                UpdateWatching();
            active.Remove(t);
            if (!closing)
            {
                UpdateRow(t);
                if (ReferenceEquals(Current, t))
                {
                    bool queued = ReferenceEquals(pendingPreflight, t);
                    if (queued)
                        pendingPreflight = null;
                    NotifyDetails();
                    if (ReportVisible && !linked.IsCancellationRequested && (state == "连接中" || queued))
                        StartPreflight(t);
                    if (VersionsVisible && (affectsReleases || state == "预检中" && VersionText.Length == 0))
                        _ = LoadVersionsAsync(t);
                    if (InfoVisible && state == "部署中" && t.Snapshot == null)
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
        if (active.TryGetValue(t, out var c))
            c.Cancel();
    }

    /// <summary>
    /// 取消当前批次和所有已启动的单机任务。
    /// </summary>
    void StopAll()
    {
        batch?.Cancel();
        foreach (var s in active.Values.ToArray())
            s.Cancel();
    }

    /// <summary>
    /// 首次连接时要求用户确认指纹，再读取主机系统和架构。
    /// </summary>
    /// <param name="t">当前操作的服务器。</param>
    internal Task TestAsync(Target t) => RunGuardedAsync(() => RunOperationAsync(t, "连接中", async ct =>
    {
        t.Validate();
        if (t.Pin == "")
        {
            using var probe = new Remote(t);
            var hash = await probe.ProbeAsync(ct);
            if (!await dialogs.ConfirmAsync(Translate("核对 SSH 主机指纹", "Verify SSH host key"), Translate($"{t.Host}:{t.Port}\nSHA256:{hash}\n\n请与服务器管理员提供的指纹核对，仅在一致时确认信任。", $"{t.Host}:{t.Port}\nSHA256:{hash}\n\nCompare with a fingerprint supplied by the administrator. Trust only if they match.")))
                throw new Exception(Translate("未信任主机", "Host not trusted"));
            t.Pin = hash;
            Config.Save(items, packages);
        }
        using var r = new Remote(t);
        var runtime = await EnsureRuntimeAsync(t, r, ct, false, true);
        await ReadSnapshotAsync(t, r, ct);
        return Translate("SSH 已连接 · ", "SSH connected · ") + "Linux " + t.Arch + " · " + runtime;
    }, "已连接"));

    readonly SemaphoreSlim installationGate = new(1, 1);

    /// <summary>自动匹配架构及运行时，批量任务逐台确认安装，拒绝时仍允许 SSH 测试成功。</summary>
    async Task<string> EnsureRuntimeAsync(Target target, Remote remote, CancellationToken token, bool web = false, bool connectionOnly = false)
    {
        var found = await remote.DetectAsync(token);
        if (found.Missing(target.Net, web) != "")
        {
            await installationGate.WaitAsync(token);
            try
            {
                found = await remote.DetectAsync(token);
                if (found.Missing(target.Net, web) != "")
                {
                    string package = found.Missing(target.Net, web);
                    var installHint = package.Contains("dotnet-sdk-") ? Translate("\n从 dot.net 下载官方脚本并执行", "\nDownload the official script from dot.net and run") +
                        $"\nsudo ./dotnet-install.sh --version latest --install-dir /usr/share/dotnet --channel {target.Net}.0" : "";
                    if (!await dialogs.ConfirmAsync(Translate("安装缺少的依赖？", "Install missing dependencies?"),
                        Translate($"{target.Name} · {target.Host} 缺少部署依赖。是否使用 sudo 安装 {package}？系统工具使用 APT。{installHint}",
                            $"{target.Name} · {target.Host} is missing dependencies. Use sudo to install {package}? System tools use APT. {installHint}")))
                    {
                        var message = Translate("未安装 ", "Missing ") + package;
                        if (connectionOnly)
                            return message;
                        throw new InvalidOperationException(message);
                    }
                    token.ThrowIfCancellationRequested();
                    Log(target.Name + Translate(" · 正在安装 ", " · Installing ") + package);
                    await remote.InstallRuntimeAsync(found, web, token);
                    found = await remote.DetectAsync(token);
                    if (found.Missing(target.Net, web) != "")
                        throw new InvalidOperationException(Translate("安装后仍未检测到 ", "Still missing after installation: ") + package);
                }
            }
            finally { installationGate.Release(); }
        }
        return (found.Web ? ".NET + ASP.NET Core " : ".NET ") + target.Net + ".0";
    }

    Target? pendingPreflight;

    /// <summary>进入预检页或连接完成时仅检查当前目标，正在执行的预检不重复排队。</summary>
    void StartPreflight(Target target)
    {
        if (closing || !ReportVisible || !ReferenceEquals(Current, target))
            return;
        if (active.ContainsKey(target))
        {
            if (target.State != "预检中")
            {
                pendingPreflight = target;
                OnPropertyChanged(nameof(StatusReport));
            }
            return;
        }
        if (preview)
        {
            target.Report = Translate("离线演示 · 未连接服务器", "Offline preview · No server contacted") + "\n\n" +
                string.Join("\n", PackageCatalog.Resolve(target, packages).Select(profile => profile.Name + " · " + profile.Settings.Unit));
            OnPropertyChanged(nameof(StatusReport));
            return;
        }
        _ = RunGuardedAsync(() => RunOperationAsync(target, "预检中", ct => CheckPackagesAsync(target, ct), "预检通过"));
    }

    /// <summary>按包执行预检，SSH 失效时停止后续检查，其他错误保留在报告中。</summary>
    async Task<string> CheckPackagesAsync(Target t, CancellationToken ct)
    {
        var checks = new List<string>();
        bool failed = false;
        foreach (var profile in PackageCatalog.Resolve(t, packages))
        {
            ct.ThrowIfCancellationRequested();
            var target = profile.Bind(t);
            checks.Add(profile.Name + " · " + target.Unit);
            using var remote = new Remote(target);
            bool connecting = false;
            try
            {
                await Task.Run(target.CheckSource, ct);
                checks.Add(Translate("本地路径及发布来源检查通过", "Local source check passed"));
                connecting = true;
                checks.Add(await EnsureRuntimeAsync(target, remote, ct));
                checks.Add(await remote.ApplyAsync("check", Guid.NewGuid().ToString("N"), ct));
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                failed = true;
                checks.Add(e.Message);
                if (connecting && !remote.IsConnected)
                {
                    t.SshVerified = false;
                    if (ReferenceEquals(Current, t) && MonitorVisible)
                        ResetMonitor(Translate("SSH 连接已断开", "SSH disconnected"));
                    break;
                }
            }
        }
        t.Report = string.Join("\n\n", checks);
        if (failed)
            throw new Exception(t.Report);
        return t.Report;
    }

    /// <summary>
    /// 确认当前项目的目标集合后分批执行，遵循失败停止策略。
    /// </summary>
    /// <param name="retry">为真时只处理部署失败的目标。</param>
    Task BatchAsync(bool retry) => RunGuardedAsync(async () =>
    {
        if (batch != null || !Writable())
            return;
        var targets = Visible().Where(t => !retry || t.State == "部署失败").ToArray();
        if (targets.Length == 0)
        {
            Log(Translate("没有符合条件的服务器", "No matching targets"));
            return;
        }
        if (!await dialogs.ConfirmAsync(Translate("确认批量部署", "Confirm batch deployment"), Translate($"将部署 {targets.Length} 台。搜索框仅定位，不改变项目范围。\n", $"Deploy to {targets.Length} targets? Search only locates servers and does not restrict the project scope.\n") + string.Join("\n", targets.Select(t => t.Name + " · " + t.Host + " / " + string.Join(", ", PackageCatalog.Resolve(t, packages).Select(p => p.Settings.Unit))))))
            return;
        using var c = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        batch = c;
        try
        {
            using var cache = new BuildCache(c.Token);
            foreach (var group in targets.Chunk(ParallelLimit))
            {
                if (c.IsCancellationRequested)
                    break;
                var results = await Task.WhenAll(group.Select(t => DeployAsync(t, cache, c.Token)));
                if (StopAfterFailure && results.Contains(false))
                {
                    Log(Translate("批次未全部完成，停止后续批次", "Batch incomplete. Subsequent batches stopped."), "Warn");
                    break;
                }
            }
            await cache.FinishAsync();
        }
        finally { batch = null; }
    });

    /// <summary>
    /// 为独立发布启动专属构建任务。
    /// </summary>
    /// <param name="t">当前操作的服务器。</param>
    internal Task DeployOneAsync(Target t) => RunGuardedAsync(() => DeployAsync(t, null, default));

    /// <summary>
    /// 完成远程预检、本地构建、上传、服务注册和健康验证。
    /// </summary>
    /// <param name="t">当前操作的服务器。</param>
    /// <param name="cache">批次共享构建缓存，独立部署时为空。</param>
    /// <param name="parent">上层批次的取消令牌。</param>
    /// <returns>操作完成后返回是否成功。</returns>
    Task<bool> DeployAsync(Target t, BuildCache? cache, CancellationToken parent) => RunOperationAsync(t, "部署中", async ct =>
    {
        if (t.Pin == "")
            throw new Exception(Translate("请先测试连接并确认指纹", "Test SSH and trust the fingerprint first"));
        var selected = PackageCatalog.Resolve(t, packages);
        using var single = cache == null ? new BuildCache(ct) : null;
        try
        {
            return await PackageRollout.RunAsync(t, selected, (target, remote, web, token) => EnsureRuntimeAsync(target, remote, token, web),
                target => (cache ?? single!).GetPackageAsync(target), (msg, level) => Log(msg, level), stage => Advance(t, stage), ct);
        }
        finally
        {
            if (single != null)
                await single.FinishAsync();
        }
    }, "已部署", parent);

    /// <summary>
    /// 经用户确认后请求恢复上一兼容版本并验证服务。
    /// </summary>
    /// <param name="t">当前操作的服务器。</param>
    Task RollbackAsync(Target t) => RunGuardedAsync(async () =>
    {
        if (!await dialogs.ConfirmAsync(Translate("恢复上一版本", "Restore previous release"), t.Host + " / " + t.Unit + Translate(" 将重启服务，业务数据不会回退。", " will restart. Business data is not reverted.")))
            return;
        await RunOperationAsync(t, "回滚中", async ct => { t.Validate(); using var r = new Remote(t); await EnsureRuntimeAsync(t, r, ct); return await r.ApplyAsync("rollback", Guid.NewGuid().ToString("N"), ct); });
    });



    /// <summary>向两个平台提供相同的服务操作和取消语义。</summary>
    internal void AddOperations(Target t, Action<string, string, Func<Task>> add)
    {
        if (watching.Contains(t))
            add("square", Translate("停止实时查看", "Stop watching"), () => { Stop(t); return Task.CompletedTask; });
        add("pencil", Translate("编辑服务器", "Edit server"), () => { EditServer(t); return Task.CompletedTask; });
        add("fingerprint", Translate("重新核对主机指纹", "Reset host trust"), () => RunGuardedAsync(async () =>
        {
            if (batch != null || !Writable() || active.ContainsKey(t) || !await dialogs.ConfirmAsync(Translate("清除已保存指纹", "Clear trusted host key"), t.Host + Translate(" 将断开监控，下次连接须重新核对指纹。", " will require verification on the next connection.")))
                return;
            CancelSnapshot(t);
            t.Snapshot = null;
            t.Pin = "";
            t.SshVerified = false;
            t.State = "待连接";
            Config.Save(items, packages);
            Select(t);
        }));
        add("copy", Translate("复制服务器", "Duplicate server"), () => { EditServer(t, true); return Task.CompletedTask; });
        add("clipboard-check", Translate("部署预检", "Preflight"), () => { Select(t, 2); return Task.CompletedTask; });
        foreach (var pair in new[]{(Translate("启动服务","Start service"),"start"),(Translate("停止服务","Stop service"),"stop"),(Translate("重启服务","Restart service"),"restart"),(Translate("重载服务配置","Reload service configuration"),"reload"),(Translate("重载 systemd 配置","Reload systemd"),"daemon-reload"),
            (t.UserService ? Translate("启用登录自启","Enable at login") : Translate("启用开机自启","Enable at boot"),"enable"),(t.UserService ? Translate("禁用登录自启","Disable at login") : Translate("禁用开机自启","Disable at boot"),"disable"),(Translate("查看服务状态","Service status"),"status"),(Translate("实时状态","Watch status"),"watch"),(Translate("实时服务日志","Follow logs"),"follow"),(Translate("最近 50 行日志","Last 50 lines"),"logs")})
        {
            var (label, cmd) = pair;
            var glyph = cmd switch
            {
                "start" => "play",
                "stop" => "square",
                "restart" => "rotate-cw",
                "reload" => "file-cog",
                "daemon-reload" => "refresh-cw",
                "enable" => "toggle-right",
                "disable" => "toggle-left",
                "status" => "info",
                "watch" => "activity",
                "follow" => "square-terminal",
                _ => "logs"
            };
            add(glyph, label, () => RunGuardedAsync(() => RunOperationAsync(t, label, async ct =>
            {
                t.Validate();
                using var r = new Remote(t);
                var control = t.UserService ? "systemctl --user" : "systemctl";

                var journal = t.UserService ? "journalctl --user" : "journalctl";
                if (cmd is "watch" or "follow")
                {
                    watching.Add(t);
                    UpdateWatching();
                    string cursor = "";
                    while (true)
                    {
                        string text = await r.RunAsync(cmd == "watch" ? $"{control} show {t.Unit} -p ActiveState -p SubState -p MainPID" :
                            $"{journal} --no-pager -u {t.Unit} --show-cursor " + (cursor.Length == 0 ? "-n 50" : $"--after-cursor='{cursor}'"), ct);
                        if (cmd == "follow")
                        {
                            var offset = text.LastIndexOf("-- cursor: ", StringComparison.Ordinal);
                            if (offset >= 0)
                            {
                                var candidate = text[(offset + 11)..].Trim();
                                if (System.Text.RegularExpressions.Regex.IsMatch(candidate, @"\A[A-Za-z0-9;=_-]+\z"))
                                    cursor = candidate;
                                text = text[..offset].Trim();
                            }
                        }
                        if (!string.IsNullOrEmpty(text))
                            Log(t.Name + " · " + text, "SSH");
                        await Task.Delay(2500, ct);
                    }
                }
                return label + " " + (cmd switch
                {
                    "logs" => await r.RunAsync($"{journal} --no-pager -u {t.Unit} -n 50", ct),
                    "status" => await r.RunAsync($"{control} --no-pager status {t.Unit}", ct),
                    _ => await r.ManageAsync(cmd, ct)
                });
            })));
        }
        add("undo-2", Translate("回滚上一版", "Restore previous release"), () => RollbackAsync(t));
        add("trash-2", Translate("移除本地记录", "Remove local record"), () => RunGuardedAsync(async () =>
        {
            if (batch != null || !Writable() || active.ContainsKey(t) || !await dialogs.ConfirmAsync(Translate("移除本地记录", "Remove local record"), t.Name + Translate(" · 不会删除远程文件或服务", " · Remote files and services will be kept")))
                return;
            var next = items.Where(x => !ReferenceEquals(x, t)).ToList();
            Config.Save(next, packages);
            items.Clear();
            items.AddRange(next);
            Current = Visible().FirstOrDefault();
            Refresh();
        }));
    }
}
