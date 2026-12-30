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
        if (!await dialogs.ConfirmAsync(Translate("恢复上一版本", "Restore previous release"), t.Host + " / " + t.Unit +
            (restoreConfiguration ? Translate(" 将恢复上一版程序、服务文件和自启设置。", " will restore the previous program, unit file and startup setting.")
                : Translate(" 将仅恢复上一版程序，保留当前服务配置。", " will restore the previous program with the current service configuration.")) +
            Translate("服务将重启，版本目录内的配置和数据也会切换到上一版，请先备份。外部数据不变。",
                " The service will restart with the previous directory's settings and data. Back them up first. External data is unchanged.")))
            return;
        await RunOperationAsync(t, "回滚中", async ct =>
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
            add("square", Translate("停止实时查看", "Stop watching"), () => { StopWatching(t); return Task.CompletedTask; });
        add("pencil", Translate("编辑服务器", "Edit server"), () => { EditServer(t); return Task.CompletedTask; });
        add("fingerprint", Translate("重新核对主机指纹", "Reset host trust"), () => RunGuardedAsync(async () =>
        {
            if (batch != null || saving || !Writable() || IsBusy(t) || !await dialogs.ConfirmAsync(Translate("清除已保存指纹", "Clear trusted host key"), t.Host + Translate(" 将断开监控，下次连接须重新核对指纹。", " will require verification on the next connection.")))
                return;
            await SaveAsync(items.Select(item => ReferenceEquals(item, t) ? t with { Pin = "" } : item).ToList(), packages);
            StopHeartbeat(t);
            CancelSnapshot(t);
            t.Snapshot = null;
            t.Pin = "";
            t.SshVerified = false;
            t.State = "待连接";
            UpdateRow(t);
            Select(t);
        }));
        add("copy", Translate("复制服务器", "Duplicate server"), () => { EditServer(t, true); return Task.CompletedTask; });
        add("clipboard-check", Translate("部署预检", "Preflight"), () => { Select(t, 2); return Task.CompletedTask; });
        if (t.State != "离线")
            AddRemoteOperations(t, add);
        add("trash-2", Translate("移除本地记录", "Remove local record"), () => RunGuardedAsync(async () =>
        {
            if (batch != null || saving || !Writable() || IsBusy(t) || !await dialogs.ConfirmAsync(Translate("移除本地记录", "Remove local record"), t.Name + Translate(" · 不会删除远程文件或服务", " · Remote files and services will be kept")))
                return;
            var next = items.Where(x => !ReferenceEquals(x, t)).ToList();
            await SaveAsync(next, packages);
            items.Clear();
            items.AddRange(next);
            Current = Visible().FirstOrDefault();
            Refresh();
        }));
    }

    /// <summary>仅为尚未确认失联的服务器提供远程服务控制和回滚操作。</summary>
    /// <param name="t">菜单绑定的服务目标。</param>
    /// <param name="add">接收可用动作的菜单构建器。</param>
    void AddRemoteOperations(Target t, Action<string, string, Func<Task>> add)
    {
        foreach (var (label, cmd, icon) in ServiceActions(t.UserService))
            add(icon, label, () => RunServiceActionAsync(t, label, cmd));
        add("undo-2", Translate("回滚程序", "Restore program"), () => RollbackAsync(t));
        add("undo-2", Translate("回滚程序和服务配置", "Restore program and unit"), () => RollbackAsync(t, true));
    }

    /// <summary>工作台与托盘共用服务操作目录。执行和确认均按命令标识判断。</summary>
    /// <param name="userService">是否为用户级服务。</param>
    /// <returns>本地化名称、命令标识和图标。</returns>
    static (string Label, string Command, string Icon)[] ServiceActions(bool userService) =>
    [
        (Translate("启动服务", "Start service"), "start", "play"),
        (Translate("停止服务", "Stop service"), "stop", "square"),
        (Translate("重启服务", "Restart service"), "restart", "rotate-cw"),
        (Translate("重载服务配置", "Reload service configuration"), "reload", "file-cog"),
        (Translate("重载 systemd 配置", "Reload systemd"), "daemon-reload", "refresh-cw"),
        (userService ? Translate("启用登录自启", "Enable at login") : Translate("启用开机自启", "Enable at boot"), "enable", "toggle-right"),
        (userService ? Translate("禁用登录自启", "Disable at login") : Translate("禁用开机自启", "Disable at boot"), "disable", "toggle-left"),
        (Translate("查看服务状态", "Service status"), "status", "info"),
        (Translate("实时状态", "Watch status"), "watch", "activity"),
        (Translate("实时服务日志", "Follow logs"), "follow", "square-terminal"),
        (Translate("最近 50 行日志", "Last 50 lines"), "logs", "logs")
    ];

    /// <summary>通过统一的远程互斥、日志、心跳和取消管理执行指定服务操作。</summary>
    /// <param name="t">当前绑定的服务目标。</param>
    /// <param name="label">界面显示的操作名称。</param>
    /// <param name="cmd">服务操作目录中的命令标识。</param>
    /// <returns>服务操作完成或持续查看结束的任务。</returns>
    Task RunServiceActionAsync(Target t, string label, string cmd) =>
        RunGuardedAsync(() => RunOperationAsync(t, label, async ct =>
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
            return label + " " + (cmd switch
            {
                "logs" => await r.RunAsync($"{journal} --no-pager -u {t.Unit} -n 50", ct),
                "status" => await r.RunAsync($"{control} --no-pager status {t.Unit}", ct),
                _ => await r.ManageAsync(cmd, ct)
            });
        }));
}
