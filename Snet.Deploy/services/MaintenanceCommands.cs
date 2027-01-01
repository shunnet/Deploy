namespace Snet.Deploy;

/// <summary>只读采集指令、服务管理及用户审核后的命令使用独立的非交互通道。</summary>
internal static class MaintenanceCommands
{
    /// <summary>显示服务范围、实际单元和探活地址。</summary>
    /// <param name="task">内置任务。</param>
    /// <param name="target">经过校验的有效配置。</param>
    /// <param name="options">本次采集范围。</param>
    /// <returns>供确认的操作描述。</returns>
    internal static string Describe(MaintenanceTask task, Target target, MaintenanceOptions options)
    {
        var scope = target.UserService ? "systemctl --user" : "sudo systemctl";
        var detail = task switch
        {
            MaintenanceTask.Start or MaintenanceTask.Stop or MaintenanceTask.Restart =>
                $"{scope} {task.ToString().ToLowerInvariant()} {target.Unit} · {target.Folder}",
            MaintenanceTask.ServiceStatus or MaintenanceTask.Diagnostics => target.Unit,
            MaintenanceTask.Versions => target.Folder + "/current/" + target.Entry,
            MaintenanceTask.Logs => $"{target.Unit} · {options.From:g} — {options.To:g}",
            _ => MaintenanceEngine.Label(task)
        };
        if (task == MaintenanceTask.Diagnostics)
        {
            var local = ServiceDiagnostics.Loopback(target);
            var client = ServiceDiagnostics.ClientAddress(target);
            return detail + (local == "" ? "" : " · Ubuntu GET " + local) +
                (client == null ? "" : " · Windows GET " + client.AbsoluteUri);
        }
        return task is MaintenanceTask.Start or MaintenanceTask.Restart && target.HealthUrl != ""
            ? detail + " · GET " + target.HealthUrl : detail;
    }

    /// <summary>从已校验的路径读取版本，禁止将发布包的计划版本当作线上版本。</summary>
    /// <param name="remote">当前任务独享的连接。</param>
    /// <param name="target">发布目录所属应用。</param>
    /// <param name="timeout">本项 SSH 命令的最长等待秒数。</param>
    /// <param name="token">取消及超时。</param>
    /// <returns>当前版本或空字符串。</returns>
    internal static async Task<string> VersionAsync(Remote remote, Target target, int timeout, CancellationToken token)
    {
        target.Validate();
        var text = await remote.RunAsync(Remote.Script("versions", $"base='{target.Folder}'\n"), token, timeout).ConfigureAwait(false);
        return ReleaseRecord.Parse(text)[0].Version;
    }

    /// <summary>读取入口 DLL 的实际摘要，兼容无版本标识的旧目录。</summary>
    /// <param name="remote">工作连接。</param>
    /// <param name="target">当前包的执行设置。</param>
    /// <param name="timeout">含入口文件摘要计算的最长等待秒数。</param>
    /// <param name="token">任务截止令牌。</param>
    /// <returns>当前与上一版本、入口文件摘要。</returns>
    internal static async Task<MaintenanceVersion> VersionsAsync(Remote remote, Target target, int timeout, CancellationToken token)
    {
        var raw = await remote.RunAsync(Remote.Script("versions", $"base='{target.Folder}'\ndigestEntry='{target.Entry}'\n"), token, timeout).ConfigureAwait(false);
        return MaintenanceVersion.Parse(raw);
    }

    /// <summary>执行明确授权的自定义命令，关闭交互输入，限制运行时间和回传量。</summary>
    /// <param name="remote">不复用命令台的执行会话。</param>
    /// <param name="step">已核对的命令与目标。</param>
    /// <param name="timeout">任务截止秒数。</param>
    /// <param name="token">中断执行。</param>
    /// <returns>命令的标准输出和错误摘要。</returns>
    static async Task<string> QuickAsync(Remote remote, MaintenanceStep step, int timeout, CancellationToken token)
    {
        var target = step.Target;
        var command = step.Template!;
        if (!command.AllowBatch || command.ServiceAction != "" ||
            QuickTemplate.TerminalLine(command, target, step.PackageName, step.Version) != step.Command)
            throw new InvalidDataException(App.Translate("CommandChangedReviewAgain"));
        if (command.RequiresVersion && await VersionAsync(remote, target, timeout, token).ConfigureAwait(false) != step.Version)
            throw new InvalidDataException(App.Translate("ReleaseChangedPreviewAgain"));
        var text = QuickTemplate.Expand(command, target, step.PackageName, step.Version).Replace("'", "'\\''");
        // 授权输入只进入 elevate；被执行的 shell 不能从 stdin 读取授权内容。
        var prefix = command.RequiresAdmin ? remote.AdminPrefix(true) : "";
        var run = (command.RequiresAdmin ? "elevate " : "") + $"timeout -k 2 {timeout} bash -c 'exec </dev/null; {text}'";
        var script = prefix + "set -o pipefail\n" + run + " 2>&1 | { head -c 32768; cat >/dev/null; }";
        return await remote.RunAsync("bash -c '" + script.Replace("'", "'\\''") + "'", token, timeout, command.RequiresAdmin).ConfigureAwait(false);
    }

    /// <summary>每项任务仅访问指定单机上的受管服务或本地设备信息。</summary>
    /// <param name="remote">该步骤的连接。</param>
    /// <param name="step">执行步骤。</param>
    /// <param name="options">任务设置。</param>
    /// <param name="token">本次任务取消。</param>
    /// <returns>供界面展示的结果。</returns>
    internal static async Task<string> ExecuteAsync(Remote remote, MaintenanceStep step, MaintenanceOptions options, CancellationToken token)
    {
        var target = step.Target;
        var task = step.Task;
        if (task == MaintenanceTask.QuickCommand)
            return await QuickAsync(remote, step, options.TimeoutSeconds, token).ConfigureAwait(false);
        if (task == MaintenanceTask.Resources)
        {
            var data = Sample.Parse(await remote.RunAsync(Remote.Script("monitor", "export LC_ALL=C\n"), token, options.TimeoutSeconds).ConfigureAwait(false));
            var cards = data.Gpus.Select(gpu => $"{gpu.Name} · {gpu.Load:F1}% · VRAM {gpu.Used:F1}/{gpu.Total:F1} GiB · {gpu.Temp} °C");
            return $"CPU {data.Cpu:F1}% · RAM {data.Ram:F1}% / {data.Total:F1} GiB · / {data.Disk}\n" +
                (data.Gpus.Count == 0 ? "GPU · " + data.GpuIssue : string.Join("\n", cards));
        }
        if (task == MaintenanceTask.Diagnostics)
        {
            var report = await ServiceDiagnostics.RunAsync(target, remote, options.TimeoutSeconds, token).ConfigureAwait(false);
            return report.Passed ? report.Text : throw new InvalidOperationException(report.Text);
        }
        if (MaintenanceEngine.IsServiceChange(task))
        {
            var variables = Remote.ServiceVariables(target) + $"health='{target.HealthUrl}'\n" +
                $"action=manage\nverifyChange=1\ncommand={task.ToString().ToLowerInvariant()}\n" + remote.AdminPrefix();
            return await remote.RunAsync(Remote.Script("deploy", variables), token, options.TimeoutSeconds, !target.UserService).ConfigureAwait(false);
        }
        string args = $"job={task}\n";
        if (task is MaintenanceTask.Logs or MaintenanceTask.ServiceStatus)
            args += $"flags=({(target.UserService ? "--user" : "")})\nunit='{target.Unit}'\nstart={options.From.ToUnixTimeSeconds()}\nend={options.To.ToUnixTimeSeconds()}\n";
        return await remote.RunAsync(Remote.Script("maintenance", args), token, options.TimeoutSeconds).ConfigureAwait(false);
    }
}
