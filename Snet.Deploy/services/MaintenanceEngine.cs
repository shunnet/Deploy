namespace Snet.Deploy;

/// <summary>按服务器和部署包生成确定的执行清单，在确认与执行之间保持目标不变。</summary>
internal sealed partial class MaintenanceEngine
{
    readonly Dictionary<Guid, Target> servers;
    readonly Dictionary<Guid, PackageProfile> profiles;
    readonly Dictionary<Guid, QuickCommand> commands;
    readonly Func<Target, bool> busy;
    readonly DeploymentReservations reservations;
    readonly CancellationToken lifetime;

    /// <summary>为本次弹窗捕获项目范围和快捷命令版本。</summary>
    /// <param name="hosts">当前项目范围的服务器。</param>
    /// <param name="packages">部署包清单。</param>
    /// <param name="library">打开弹窗时读取的命令库。</param>
    /// <param name="preview">演示模式禁止访问真实设备。</param>
    /// <param name="busy">检查工作台任务占用。</param>
    /// <param name="reservations">与部署共用的互斥预约表。</param>
    /// <param name="lifetime">应用生命周期。</param>
    internal MaintenanceEngine(IReadOnlyList<Target> hosts, IReadOnlyList<PackageProfile> packages,
        IReadOnlyList<QuickCommand> library, bool preview, Func<Target, bool>? busy = null,
        DeploymentReservations? reservations = null, CancellationToken lifetime = default)
    {
        Hosts = hosts;
        Packages = packages;
        Preview = preview;
        this.busy = busy ?? (_ => false);
        this.reservations = reservations ?? new();
        this.lifetime = lifetime;
        servers = hosts.ToDictionary(host => host.SessionId);
        profiles = packages.ToDictionary(package => package.Id);
        commands = library.Where(command => command.AllowBatch).ToDictionary(command => command.Id);
        Commands = commands.Values.Select(command => (command.Id, command.Group + " / " + command.Name)).ToArray();
    }

    /// <summary>允许用户勾选的项目范围。</summary>
    internal IReadOnlyList<Target> Hosts { get; }

    /// <summary>供明确指定目标应用的部署包。</summary>
    internal IReadOnlyList<PackageProfile> Packages { get; }

    /// <summary>仅列出明确允许批量执行的命令。</summary>
    internal IReadOnlyList<(Guid Id, string Name)> Commands { get; }

    /// <summary>离线预览不会创建 SSH 会话。</summary>
    internal bool Preview { get; }

    /// <summary>判断任务是否需要选定部署包。</summary>
    /// <param name="task">运维操作。</param>
    /// <param name="commandId">选定的命令标识。</param>
    /// <returns>需要明确选择部署包时返回真。</returns>
    internal bool RequiresPackage(MaintenanceTask task, Guid commandId) =>
        task is MaintenanceTask.ServiceStatus or MaintenanceTask.Start or MaintenanceTask.Stop or MaintenanceTask.Restart
            or MaintenanceTask.Logs or MaintenanceTask.Diagnostics ||
        task == MaintenanceTask.QuickCommand && commands.GetValueOrDefault(commandId)?.RequiresPackage == true;

    /// <summary>任务的本地化名称。</summary>
    /// <param name="task">内置任务。</param>
    /// <returns>界面和报告共用的名称。</returns>
    internal static string Label(MaintenanceTask task) => task switch
    {
        MaintenanceTask.SystemInfo => Translate("系统与硬件", "System & hardware"),
        MaintenanceTask.Dotnet => Translate(".NET 环境", ".NET environment"),
        MaintenanceTask.Gpu => Translate("GPU 驱动与 CUDA", "GPU driver & CUDA"),
        MaintenanceTask.Disk => Translate("磁盘与挂载", "Disks & mounts"),
        MaintenanceTask.Resources => Translate("资源快照", "Resource snapshot"),
        MaintenanceTask.Versions => Translate("软件版本", "Software versions"),
        MaintenanceTask.ServiceStatus => Translate("服务状态", "Service status"),
        MaintenanceTask.Start => Translate("启动服务", "Start service"),
        MaintenanceTask.Stop => Translate("停止服务", "Stop service"),
        MaintenanceTask.Restart => Translate("分批重启", "Rolling restart"),
        MaintenanceTask.Diagnostics => Translate("服务诊断", "Diagnostics"),
        MaintenanceTask.Logs => Translate("收集日志", "Collect logs"),
        MaintenanceTask.QuickCommand => Translate("快捷命令", "Quick command"),
        _ => throw new InvalidDataException(Translate("未知任务", "Unknown task"))
    };

    /// <summary>检查批次参数与命令可信来源，防止重放含写入的混合方案。</summary>
    /// <param name="options">本次任务参数。</param>
    void Validate(MaintenanceOptions options)
    {
        var tasks = options.Tasks;
        if (tasks is not { Length: > 0 } || tasks.Any(task => !Enum.IsDefined(task)) || tasks.Distinct().Count() != tasks.Length ||
            options.Concurrency is < 1 or > 12 || options.TimeoutSeconds is < 5 or > 600 || options.IntervalSeconds is < 0 or > 600)
            throw new InvalidDataException(Translate("请选择任务并检查并发数、间隔和超时。", "Check tasks, concurrency, interval and timeout."));
        if (tasks.Contains(MaintenanceTask.Logs) && (options.From >= options.To || options.To - options.From > TimeSpan.FromDays(7) ||
            options.To > DateTimeOffset.Now.AddMinutes(1)))
            throw new InvalidDataException(Translate("日志范围应在过去，最长 7 天。", "Choose a past log interval of up to seven days."));
        var quick = tasks.Contains(MaintenanceTask.QuickCommand);
        if (quick && !commands.ContainsKey(options.QuickCommandId))
            throw new InvalidDataException(Translate("该命令不存在或未允许批量执行。", "Command missing or not enabled for batch use."));
        if ((tasks.Any(task => RequiresPackage(task, options.QuickCommandId)) ||
            tasks.Contains(MaintenanceTask.Versions) && options.PackageId != Guid.Empty) && !profiles.ContainsKey(options.PackageId))
            throw new InvalidDataException(Translate("请明确选择要操作的部署包。", "Choose a target package."));
        if (tasks.Length > 1 && (tasks.Any(IsServiceChange) || quick && !commands[options.QuickCommandId].IsTrustedReadOnly))
            throw new InvalidDataException(Translate("写入操作和自定义命令须单独执行。", "Run changes and custom commands separately."));
    }

    /// <summary>即时检查连接、批准状态及其他工作台任务。</summary>
    /// <param name="host">清单内的原始服务器。</param>
    /// <returns>不可执行原因，空字符串表示可执行。</returns>
    string Blocked(Target host)
    {
        if (busy(host) || reservations.Contains(host) || host.State == "部署中")
            return Translate("服务器忙", "Server busy");
        if (host.State == "离线" || !host.SshVerified || !Preview && (!host.Approved || string.IsNullOrWhiteSpace(host.Pin)))
            return Translate("请先测试 SSH 连接并确认指纹", "Test SSH and verify the host key first");
        return "";
    }

    /// <summary>按顺序展开主机和关联部署包，保留不可执行项作为明确的跳过记录。</summary>
    /// <param name="hosts">明确勾选的服务器。</param>
    /// <param name="options">审核参数。</param>
    /// <returns>待确认的有序步骤。</returns>
    internal IReadOnlyList<MaintenanceStep> Plan(IReadOnlyList<Target> hosts, MaintenanceOptions options)
    {
        Validate(options);
        if (hosts.Count == 0 || hosts.Any(host => !ReferenceEquals(servers.GetValueOrDefault(host.SessionId), host)) ||
            hosts.DistinctBy(host => host.SessionId).Count() != hosts.Count)
            throw new InvalidDataException(Translate("请选择当前范围内的服务器，不能重复。", "Select distinct servers in this scope."));
        var plan = new List<MaintenanceStep>();
        foreach (var host in hosts)
        {
            var blocked = Blocked(host);
            foreach (var task in options.Tasks)
            {
                var ids = task == MaintenanceTask.Versions && options.PackageId == Guid.Empty && host.PackageIds.Length != 0
                    ? host.PackageIds : new[] { options.PackageId };
                foreach (var id in ids)
                {
                    if (plan.Count >= 4096)
                        throw new InvalidDataException(Translate("本次超过 4096 项，请分批选择。", "Select up to 4096 operations at a time."));
                    var app = task == MaintenanceTask.Versions || RequiresPackage(task, options.QuickCommandId);
                    var profile = app ? profiles.GetValueOrDefault(id) : null;
                    string reason = blocked;
                    if (reason == "" && app && (profile == null || !host.PackageIds.Contains(id)))
                        reason = Translate("未关联此部署包", "Package not assigned");
                    var template = task == MaintenanceTask.QuickCommand ? commands[options.QuickCommandId] : null;
                    var confirm = IsServiceChange(task) || template is { IsTrustedReadOnly: false } or { RequiresConfirmation: true } or { RequiresAdmin: true };
                    var target = profile?.Bind(host) ?? host with { };
                    var name = profile?.Name ?? "";
                    var command = "";
                    if (reason == "")
                    {
                        try
                        {
                            if (app)
                                target.Validate();
                            else
                                target.ValidateConnection();
                            command = template == null ? MaintenanceCommands.Describe(task, target, options) :
                                template.RequiresVersion ? "" : QuickTemplate.TerminalLine(template, target, name, "");
                        }
                        catch (InvalidDataException error) { reason = error.Message; }
                    }
                    plan.Add(new(host, task, name, command, reason, confirm) { Target = target, Template = template });
                }
            }
        }
        if (plan.Where(step => step.RequiresConfirmation && step.SkipReason == "")
            .GroupBy(step => (step.Host.Host.ToUpperInvariant(), step.Host.Port)).Any(group => group.Select(s => s.Host.SessionId).Distinct().Count() > 1))
            throw new InvalidDataException(Translate("同一 SSH 地址有多条记录，请只选择其中一条。", "Select a single record for each SSH endpoint."));
        return plan;
    }

    /// <summary>只有这三类任务可调用受服务归属检查保护的管理入口。</summary>
    /// <param name="task">待执行任务。</param>
    /// <returns>是否变更服务状态。</returns>
    internal static bool IsServiceChange(MaintenanceTask task) =>
        task is MaintenanceTask.Start or MaintenanceTask.Stop or MaintenanceTask.Restart;
}
