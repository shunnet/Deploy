namespace Snet.Deploy;

/// <summary>为行菜单绑定当前服务的查询、订阅、回滚和管理命令。</summary>
internal sealed partial class MainWindowModel
{
    /// <summary>
    /// 经用户确认后请求恢复上一兼容版本并验证服务。
    /// </summary>
    /// <param name="t">当前操作的服务器。</param>
    /// <param name="restoreConfiguration">是否同时恢复快照中的服务单元和自启状态。</param>
    /// <returns>回滚确认与执行任务。</returns>
    Task RollbackAsync(Target t, bool restoreConfiguration = false) => RunGuardedAsync(async () =>
    {
        if (!await dialogs.ConfirmAsync(App.Translate("恢复上一版本"), t.Host + " / " + t.Unit +
            (restoreConfiguration ? App.Translate("WillRestorePreviousProgramUnitFile")
                : App.Translate("WillRestorePreviousProgramCurrentService")) +
            App.Translate("ServiceWillRestartPreviousDirectoryS")))
            return;
        await RunOperationAsync(t, TargetState.Restoring, async ct =>
        {
            t.Validate();
            await using var remote = new Remote(t);
            await EnsureRuntimeAsync(t, remote, ct);
            return await remote.ApplyAsync("rollback", Guid.NewGuid().ToString("N"), ct, restoreConfiguration: restoreConfiguration);
        });
    });

    /// <summary>构建当前服务器、当前服务的管理菜单。</summary>
    /// <param name="t">菜单绑定的服务器及当前服务。</param>
    /// <param name="add">接收图标、标题及异步动作的菜单构建器。</param>
    internal void AddOperations(Target t, Action<string, string, Func<Task>> add)
    {
        if (watching.Contains(t))
            add("square", App.Translate("停止实时查看"), () => { StopWatching(t); return Task.CompletedTask; });
        add("pencil", App.Translate("编辑服务器"), () => { EditServer(t); return Task.CompletedTask; });
        add("fingerprint", App.Translate("重新核对主机指纹"), () => RunGuardedAsync(async () =>
        {
            if (batch != null || saving || !Writable() || IsBusy(t) || !await dialogs.ConfirmAsync(App.Translate("清除已保存指纹"), App.Format("ResetFingerprintFormat", t.Host)))
                return;
            await SaveAsync(items.Select(item => ReferenceEquals(item, t) ? t with { Pin = "" } : item).ToList(), packages);
            StopHeartbeat(t);
            CancelSnapshot(t);
            t.Snapshot = null;
            t.Pin = "";
            t.SshVerified = false;
            t.State = TargetState.Pending;
            UpdateRow(t);
            Select(t);
        }));
        add("copy", App.Translate("复制服务器"), () => { EditServer(t, true); return Task.CompletedTask; });
        add("clipboard-check", App.Translate("部署预检"), () => { Select(t, 2); return Task.CompletedTask; });
        add("heart-pulse", App.Translate("DiagnoseCurrentService"), () => RunGuardedAsync(() => DiagnoseServiceAsync(t)));
        if (t.State != TargetState.Offline)
            AddRemoteOperations(t, add);
        add("trash-2", App.Translate("移除本地记录"), () => RunGuardedAsync(async () =>
        {
            if (batch != null || saving || !Writable() || IsBusy(t) || !await dialogs.ConfirmAsync(App.Translate("移除本地记录"), App.Format("RemoveLocalHostFormat", t.Name)))
                return;
            var next = items.Where(x => !ReferenceEquals(x, t)).ToList();
            await SaveAsync(next, packages);
            items.Clear();
            items.AddRange(next);
            Current = Visible().FirstOrDefault();
            Refresh();
        }));
    }

    /// <summary>只向运维窗口传递当前行和当前绑定包，离线或尚未确认的主机由调度器给出跳过原因。</summary>
    /// <param name="server">单击更多菜单时选中的原始服务器。</param>
    /// <returns>诊断窗口关闭并释放预约后的任务。</returns>
    Task DiagnoseServiceAsync(Target server)
    {
        if (openingMaintenance || closing || loading || saving || !preview && !Writable() ||
            !ReferenceEquals(Current, server) || !items.Any(item => ReferenceEquals(item, server)))
            return Task.CompletedTask;
        var profile = packages.FirstOrDefault(item => item.Id == server.ActivePackageId);
        if (profile == null || !server.PackageIds.Contains(profile.Id))
            throw new InvalidDataException(App.Translate("ChooseTargetPackage"));
        var engine = new MaintenanceEngine([server], [profile], [], preview,
            host => closing || saving || IsBusy(host) || !ReferenceEquals(Current, host) ||
                host.ActivePackageId != profile.Id || !items.Any(item => ReferenceEquals(item, host)),
            reservations, lifetime.Token);
        var dialog = new MaintenanceWindow(engine, diagnose: true) { Owner = Application.Current.MainWindow };
        try { dialog.ShowDialog(); }
        finally
        {
            UpdateRow(server);
            ResumePreflight();
            NotifyDetails();
        }
        return Task.CompletedTask;
    }

    /// <summary>仅为尚未确认失联的服务器提供远程服务控制和回滚操作。</summary>
    /// <param name="t">菜单绑定的服务目标。</param>
    /// <param name="add">接收可用动作的菜单构建器。</param>
    void AddRemoteOperations(Target t, Action<string, string, Func<Task>> add)
    {
        foreach (var (state, cmd, icon) in ServiceActions())
            add(icon, state.Text(t.UserService), () => RunServiceActionAsync(t, state, cmd));
        add("undo-2", App.Translate("回滚程序"), () => RollbackAsync(t));
        add("undo-2", App.Translate("回滚程序和服务配置"), () => RollbackAsync(t, true));
    }

    /// <summary>工作台与托盘共用服务操作目录。执行和确认均按命令标识判断。</summary>
    /// <returns>操作状态、命令标识和图标。</returns>
    static (TargetState State, string Command, string Icon)[] ServiceActions() =>
    [
        (TargetState.StartService, "start", "play"),
        (TargetState.StopService, "stop", "square"),
        (TargetState.RestartService, "restart", "rotate-cw"),
        (TargetState.ReloadService, "reload", "file-cog"),
        (TargetState.ReloadSystemd, "daemon-reload", "refresh-cw"),
        (TargetState.EnableService, "enable", "toggle-right"),
        (TargetState.DisableService, "disable", "toggle-left"),
        (TargetState.ServiceStatus, "status", "info"),
        (TargetState.WatchService, "watch", "activity"),
        (TargetState.FollowLogs, "follow", "square-terminal"),
        (TargetState.RecentLogs, "logs", "logs")
    ];

    /// <summary>通过统一的远程互斥、日志、心跳和取消管理执行指定服务操作。</summary>
    /// <param name="t">当前绑定的服务目标。</param>
    /// <param name="state">不依赖语言的服务操作状态。</param>
    /// <param name="cmd">服务操作目录中的命令标识。</param>
    /// <returns>服务操作完成或持续查看结束的任务。</returns>
    Task RunServiceActionAsync(Target t, TargetState state, string cmd) =>
        RunGuardedAsync(() => RunOperationAsync(t, state, async ct =>
        {
            t.Validate();
            await using var r = new Remote(t);
            await r.OpenShellAsync(ct);
            StartHeartbeat(t);
            var control = t.UserService ? "systemctl --user" : "systemctl";

            var journal = t.UserService ? "journalctl --user" : "journalctl";
            if (cmd is "watch" or "follow")
            {
                watching.Add(t);
                UpdateWatching();
                UpdateRow(t);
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
                        Log(t.Name + " · " + text, "SSH", target: t);
                    await Task.Delay(2500, ct);
                }
            }
            return state.Text(t.UserService) + " " + (cmd switch
            {
                "logs" => await r.RunAsync($"{journal} --no-pager -u {t.Unit} -n 50", ct),
                "status" => await r.RunAsync($"{control} --no-pager status {t.Unit}", ct),
                _ => await r.ManageAsync(cmd, ct)
            });
        }));
}
