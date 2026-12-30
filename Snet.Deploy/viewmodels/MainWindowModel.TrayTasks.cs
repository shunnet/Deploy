namespace Snet.Deploy;

/// <summary>从当前工作台生成跨项目任务摘要，用原始服务器与操作实例约束托盘指令。</summary>
internal sealed partial class MainWindowModel
{
    /// <summary>只读内存状态，不创建工作区、轮询服务器或遍历文件队列。</summary>
    /// <returns>所有服务器的状态计数和优先图标。</returns>
    internal TrayStatus GetTrayStatus()
    {
        int online = 0, deploying = 0, transferring = 0, failed = 0;
        foreach (var target in items)
        {
            if (HasConnection(target))
                online++;
            if (target.LastDeployment == DeploymentOutcome.Running)
                deploying++;
            if (browsers.TryGetValue(target, out var browser) && browser.Running)
                transferring++;
            if (target.State is "离线" or "操作失败" or "部署失败" || target.LastDeployment == DeploymentOutcome.Failed)
                failed++;
        }
        return TrayStatus.Create(items.Count, online, deploying, transferring, failed);
    }

    /// <summary>托盘悬停只读取一个活动任务，优先部署，不构建完整菜单或枚举断点。</summary>
    /// <returns>当前活动任务，无可操作任务时为空。</returns>
    internal TrayTaskInfo? GetActiveTrayTask()
    {
        FileBrowserViewModel? transferring = null;
        foreach (var target in items)
        {
            if (target.LastDeployment == DeploymentOutcome.Running && active.TryGetValue(target, out var operation) &&
                !operation.IsCancellationRequested)
                return DescribeDeployment(target);
            if (transferring == null && browsers.TryGetValue(target, out var browser) && browser.CanPause)
                transferring = browser;
        }
        return transferring?.ActiveTrayTransfer;
    }

    /// <summary>按需构建任务明细，菜单关闭时不为每次传输进度创建整个任务列表。</summary>
    /// <returns>运行中的部署、文件和可恢复的暂停记录。</returns>
    internal IReadOnlyList<TrayTaskInfo> GetTrayTasks()
    {
        var tasks = new List<TrayTaskInfo>();
        foreach (var target in items)
        {
            if (target.LastDeployment == DeploymentOutcome.Running)
                tasks.Add(DescribeDeployment(target));
            if (browsers.TryGetValue(target, out var browser))
                browser.AppendTrayTasks(tasks, !preview && !saving && !IsBusy(target) && HasConnection(target));
        }
        return tasks;
    }

    /// <summary>仅上传阶段显示当前 ZIP 的应答进度，不换算预检或服务安装的虚构百分比。</summary>
    /// <param name="target">正在部署的服务器。</param>
    /// <returns>与服务器当前部署阶段一致的菜单条目。</returns>
    TrayTaskInfo DescribeDeployment(Target target)
    {
        var package = deployingPackages.GetValueOrDefault(target.SessionId);
        string name = package.Name ??
            packages.FirstOrDefault(profile => profile.Id == target.ActivePackageId)?.Name ?? target.Service;
        var operation = active.GetValueOrDefault(target);
        var stage = operation is { IsCancellationRequested: true } ? Translate("正在取消", "Cancelling") :
            DeploymentStage(target.Stage) ?? Translate("部署中", "Deploying");
        var progress = TrayTaskInfo.DescribeUpload(target.Stage == 3 ? package.Upload : null);
        return new TrayTaskInfo(target, true, name, stage, progress.Percent, progress.Size, progress.Speed, false, false,
            operation is { IsCancellationRequested: false }) { Operation = operation };
    }

    /// <summary>复用现有停止、暂停及续传入口，不让弹出菜单期间的目标切换影响其他任务。</summary>
    /// <param name="task">菜单打开时捕获的任务。</param>
    /// <param name="action">pause、resume 或 cancel。</param>
    /// <returns>任务控制请求或指定条目的续传过程。</returns>
    internal Task RunTrayTaskAsync(TrayTaskInfo task, string action) => RunGuardedAsync(async () =>
    {
        var target = task.Server;
        if (closing || preview || !items.Any(item => ReferenceEquals(item, target)))
            return;
        if (task.IsDeployment)
        {
            if (action == "cancel" && task.CanCancel && target.LastDeployment == DeploymentOutcome.Running &&
                active.TryGetValue(target, out var operation) && operation == task.Operation)
                Stop(target);
            return;
        }
        if (!browsers.TryGetValue(target, out var browser))
            return;
        if (action != "resume")
        {
            browser.ControlTrayTransfer(task, action);
            return;
        }
        if (!task.CanResume || task.Row == null || Files != browser || !FilesVisible)
            return;
        // 主窗口已定位到相应磁盘页。等待该页原有读取，期间不重连、不额外查询目录。
        var opening = openingFiles;
        await opening;
        if (closing || Files != browser || opening != openingFiles || !FilesVisible || !ReferenceEquals(Current, target))
            return;
        if (saving || IsBusy(target) || !browser.CanResume || !task.Row.Paused || !browser.Queue.Contains(task.Row))
        {
            Log(target.Name + Translate(" · 暂不可继续，请在磁盘页核对任务。", " · Cannot resume. Check the queue in Disks."), "Warn", target);
            return;
        }
        await browser.QueueActionAsync(task.Row, "resume");
    });
}
