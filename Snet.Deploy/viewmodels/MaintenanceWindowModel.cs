using System.Globalization;
using MaterialDesignThemes.Wpf;

namespace Snet.Deploy;

/// <summary>批量运维窗口模型，编辑对象独立于主界面，任务执行前按标识重新校验。</summary>
internal sealed partial class MaintenanceWindowModel : BindNotify
{
    readonly MaintenanceEngine engine;
    readonly MaintenanceStore? store;
    MaintenanceChoice? command;
    string range;
    string notice = "";

    /// <summary>创建单次运维会话，离线演示既不连接服务器，也不写入用户配置。</summary>
    /// <param name="engine">主窗口提供的设备范围和执行器。</param>
    internal MaintenanceWindowModel(MaintenanceEngine engine)
    {
        this.engine = engine;
        store = engine.Preview ? null : new MaintenanceStore(Config.Root);
        Targets = new(engine.Hosts);
        var projects = engine.Hosts.Select(server => server.Project).Distinct().ToArray();
        var scope = projects.Length == 1 && projects[0] != "" ? projects[0] : Translate("当前项目范围", "Current scope");
        Scope = scope + Translate($" · {engine.Hosts.Count} 台", $" · {engine.Hosts.Count} servers")
            + (engine.Preview ? Translate(" · 离线预览", " · Offline preview") : "");
        Tasks = Enum.GetValues<MaintenanceTask>().OrderBy(task => MaintenanceEngine.IsServiceChange(task) || task == MaintenanceTask.QuickCommand)
            .Select(task => new MaintenanceTaskChoice(task, Toggle)).ToArray();
        Tasks.First(item => item.Task == MaintenanceTask.SystemInfo).Selected = true;
        Packages = [new(Guid.Empty, Translate("未指定（版本检查时为全部关联包）", "Unspecified (all assigned for versions)")),
            .. engine.Packages.Select(item => new MaintenanceChoice(item.Id, item.Name))];
        Package = Packages[0];
        Commands = [new(Guid.Empty, Translate("选择允许批量执行的命令", "Choose a batch-enabled command")),
            .. engine.Commands.Select(item => new MaintenanceChoice(item.Id, item.Name))];
        command = Commands[0];
        range = Ranges[0];
        From = LocalTime(DateTimeOffset.Now.AddHours(-1));
        To = LocalTime(DateTimeOffset.Now);
        RunCommand = new AsyncRelayCommand(() => ExecuteAsync(false));
        RetryCommand = new AsyncRelayCommand(() => ExecuteAsync(true));
        StopCommand = new RelayCommand(Cancel);
        ShowLogCommand = new RelayCommand(() => Selected = null);
        AppendLog(ActivityLog.Format("Info", DateTimeOffset.Now,
            Translate("就绪。执行后可选择单条结果查看详情。", "Ready. Select a result after running to view details.")));
        ExportCommand = new AsyncRelayCommand(ExportAsync);
        SavePlanCommand = new AsyncRelayCommand(() => ChangePlanAsync(false));
        DeletePlanCommand = new AsyncRelayCommand(() => ChangePlanAsync(true));
        HistoryCommand = new AsyncRelayCommand(ShowHistoryAsync);
    }

    /// <summary>顶部标题明确显示作用的项目范围。</summary>
    public string Scope { get; }

    /// <summary>独立勾选的设备树。</summary>
    public MaintenanceTargets Targets { get; }

    /// <summary>快速全选当前筛选结果。</summary>
    public IRelayCommand SelectVisibleCommand => Targets.SelectVisibleCommand;

    /// <summary>可组合的只读任务和独占的写入任务。</summary>
    public MaintenanceTaskChoice[] Tasks { get; }

    /// <summary>可选部署包，首项表示未指定。</summary>
    public MaintenanceChoice[] Packages { get; }

    /// <summary>按操作选择的部署包，不取主界面当前包。</summary>
    public MaintenanceChoice? Package
    {
        get => GetProperty(() => Package);
        set => SetProperty(() => Package, value);
    }

    /// <summary>仅包含命令库中明确允许批量执行的命令。</summary>
    public MaintenanceChoice[] Commands { get; }

    /// <summary>待按目标展开的快捷命令。</summary>
    public MaintenanceChoice? Command
    {
        get => command;
        set
        {
            command = value;
            OnPropertyChanged(nameof(Command));
            OnPropertyChanged(nameof(ShowPackage));
        }
    }

    /// <summary>日志时间范围选项。</summary>
    public string[] Ranges { get; } = [Translate("最近一小时", "Last hour"), Translate("今天", "Today"),
        Translate("最近三天", "Last 3 days"), Translate("自定义", "Custom")];

    /// <summary>当前日志时间范围。</summary>
    public string Range
    {
        get => range;
        set
        {
            range = value ?? Ranges[0];
            OnPropertyChanged(nameof(Range));
            OnPropertyChanged(nameof(CustomTime));
        }
    }

    /// <summary>自定义日志起始时间，按本机时区解析。</summary>
    public string From { get; set; }

    /// <summary>自定义日志截止时间。</summary>
    public string To { get; set; }

    /// <summary>按发布策略界面提供可直接输入的并发、间隔和超时编辑器。</summary>
    public MaintenanceLimit[] Limits { get; } =
    [
        new(Translate("批次并发", "Parallel"), PackIconKind.ServerNetwork, 1, 1, 12),
        new(Translate("间隔 (s)", "Delay (s)"), PackIconKind.ClockOutline, 10, 0, 600),
        new(Translate("超时 (s)", "Timeout (s)"), PackIconKind.TimerOutline, 60, 5, 600)
    ];

    /// <summary>批次并发数。</summary>
    public int Concurrency { get => Limits[0].Value; set => Limits[0].Value = value; }

    /// <summary>写入批次之间的秒数。</summary>
    public int Interval { get => Limits[1].Value; set => Limits[1].Value = value; }

    /// <summary>单任务最大执行秒数。</summary>
    public int Timeout { get => Limits[2].Value; set => Limits[2].Value = value; }

    /// <summary>失败后停止后续批次。</summary>
    public bool StopOnFailure { get; set; } = true;

    /// <summary>是否需要选择快捷命令。</summary>
    public bool ShowCommand => Tasks.Any(item => item.Selected && item.Task == MaintenanceTask.QuickCommand);

    /// <summary>版本检查支持全选，其他应用任务要求指定包。</summary>
    public bool ShowPackage => Tasks.Any(item => item.Selected && (item.Task == MaintenanceTask.Versions ||
        engine.RequiresPackage(item.Task, Command?.Id ?? Guid.Empty)));

    /// <summary>是否展示日志范围。</summary>
    public bool ShowTime => Tasks.Any(item => item.Selected && item.Task == MaintenanceTask.Logs);

    /// <summary>是否展示自定义时间编辑区。</summary>
    public bool CustomTime => ShowTime && range == Ranges[3];

    /// <summary>底部的运行状态与校验信息。</summary>
    public string Notice
    {
        get => notice;
        private set
        {
            notice = value;
            OnPropertyChanged(nameof(Notice));
            OnPropertyChanged(nameof(Status));
        }
    }

    /// <summary>默认说明离线、忙碌和未绑定的处理方式。</summary>
    public string Status => Notice.Length > 0 ? Notice :
        Translate("离线、忙碌或未关联部署包的设备会标记为跳过。", "Offline, busy or unassigned servers are marked as skipped.");

    /// <summary>切换任务。修改服务和快捷命令独占，避免隐藏执行其他检查。</summary>
    /// <param name="choice">点击的任务。</param>
    void Toggle(MaintenanceTaskChoice choice)
    {
        if (!Editable)
            return;
        bool activate = !choice.Selected;
        if (activate)
            foreach (var item in Tasks.Where(item => choice.Exclusive || item.Exclusive))
                item.Selected = false;
        choice.Selected = activate;
        if (activate && choice.Exclusive)
        {
            Concurrency = 1;
            StopOnFailure = true;
            OnPropertyChanged(nameof(Concurrency));
            OnPropertyChanged(nameof(StopOnFailure));
        }
        Notice = "";
        UpdateFields();
    }

    /// <summary>任务或方案变更后重新计算动态表单。</summary>
    void UpdateFields()
    {
        OnPropertyChanged(nameof(ShowTime));
        OnPropertyChanged(nameof(CustomTime));
        OnPropertyChanged(nameof(ShowCommand));
        OnPropertyChanged(nameof(ShowPackage));
    }

    /// <summary>读取当前用户的显式输入，生成不再跟随表单变更的运行参数。</summary>
    /// <returns>含稳定标识与绝对时间的运维参数。</returns>
    internal MaintenanceOptions Capture()
    {
        DateTimeOffset end = DateTimeOffset.Now;
        DateTimeOffset start = end.AddHours(-1);
        if (ShowTime)
        {
            if (range == Ranges[1])
                start = new DateTimeOffset(end.LocalDateTime.Date);
            else if (range == Ranges[2])
                start = end.AddDays(-3);
            else if (CustomTime)
            {
                start = ParseTime(From);
                end = ParseTime(To);
            }
            if (start >= end || end > DateTimeOffset.Now.AddMinutes(1) || end - start > TimeSpan.FromDays(7))
                throw new InvalidDataException(Translate("请选择过去的时间段，最长 7 天。", "Select a past interval of up to 7 days."));
        }
        var options = new MaintenanceOptions
        {
            Tasks = Tasks.Where(item => item.Selected).Select(item => item.Task).ToArray(),
            PackageId = ShowPackage ? Package?.Id ?? Guid.Empty : Guid.Empty,
            QuickCommandId = ShowCommand ? Command?.Id ?? Guid.Empty : Guid.Empty,
            From = start, To = end, Concurrency = Concurrency, IntervalSeconds = Interval,
            TimeoutSeconds = Timeout, StopOnFailure = StopOnFailure
        };
        if (options.Tasks.Length == 0)
            throw new InvalidDataException(Translate("请选择任务。", "Choose a task."));
        if (ShowCommand && options.QuickCommandId == Guid.Empty)
            throw new InvalidDataException(Translate("请选择快捷命令。", "Choose a quick command."));
        if (options.PackageId == Guid.Empty && options.Tasks.Any(task => engine.RequiresPackage(task, options.QuickCommandId)))
            throw new InvalidDataException(Translate("请先选择部署包。", "Choose a package first."));
        return options;
    }

    /// <summary>显示本机时区下的日志边界。</summary>
    /// <param name="time">记录中的绝对时间。</param>
    /// <returns>分钟精度的固定格式。</returns>
    static string LocalTime(DateTimeOffset time) => time.LocalDateTime.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);

    /// <summary>拒绝无法明确转换成本机时间的输入。</summary>
    /// <param name="text">界面输入值。</param>
    /// <returns>包含本地偏移量的时间。</returns>
    static DateTimeOffset ParseTime(string text)
    {
        if (!DateTime.TryParseExact(text.Trim(), "yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
            || TimeZoneInfo.Local.IsInvalidTime(date) || TimeZoneInfo.Local.IsAmbiguousTime(date))
            throw new InvalidDataException(Translate("请填写有效本地时间 yyyy-MM-dd HH:mm。", "Enter a valid local time using yyyy-MM-dd HH:mm."));
        return new(date);
    }
}
