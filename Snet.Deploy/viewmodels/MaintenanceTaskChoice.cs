using MaterialDesignThemes.Wpf;

namespace Snet.Deploy;

/// <summary>运维任务选择项，状态变化由窗口模型统一协调。</summary>
internal sealed class MaintenanceTaskChoice : BindNotify
{
    /// <summary>构建单个选择项与切换命令。</summary>
    /// <param name="task">运维类别。</param>
    /// <param name="toggle">切换及互斥控制回调。</param>
    internal MaintenanceTaskChoice(MaintenanceTask task, Action<MaintenanceTaskChoice> toggle)
    {
        Task = task;
        Command = new RelayCommand(() => toggle(this));
    }

    /// <summary>任务枚举，保存时使用稳定值。</summary>
    public MaintenanceTask Task { get; }

    /// <summary>与后端报告一致的任务名称。</summary>
    public string Label => MaintenanceEngine.Label(Task);

    /// <summary>任务对应图标。</summary>
    public PackIconKind Icon => IconFor(Task);

    /// <summary>选择任务、审核操作与查看结果时使用同一套任务图标。</summary>
    /// <param name="task">当前步骤的运维类别。</param>
    /// <returns>与任务含义对应的 Material Design 图标。</returns>
    internal static PackIconKind IconFor(MaintenanceTask task) => task switch
    {
        MaintenanceTask.SystemInfo => PackIconKind.Server,
        MaintenanceTask.Dotnet => PackIconKind.CubeOutline,
        MaintenanceTask.Gpu => PackIconKind.Memory,
        MaintenanceTask.Disk => PackIconKind.Harddisk,
        MaintenanceTask.Resources => PackIconKind.ChartLine,
        MaintenanceTask.Versions => PackIconKind.History,
        MaintenanceTask.ServiceStatus => PackIconKind.CogOutline,
        MaintenanceTask.Start => PackIconKind.PlayOutline,
        MaintenanceTask.Stop => PackIconKind.StopCircleOutline,
        MaintenanceTask.Restart => PackIconKind.Restart,
        MaintenanceTask.Diagnostics => PackIconKind.HeartPulse,
        MaintenanceTask.Logs => PackIconKind.FileDocumentOutline,
        _ => PackIconKind.Console
    };

    /// <summary>是否为独占的操作任务。自定义命令保守按写入处理。</summary>
    public bool Exclusive => Task is MaintenanceTask.Start or MaintenanceTask.Stop or MaintenanceTask.Restart or MaintenanceTask.QuickCommand;

    /// <summary>是否勾选此任务。</summary>
    public bool Selected
    {
        get => GetProperty(() => Selected);
        internal set => SetProperty(() => Selected, value);
    }

    /// <summary>点击任务整行或键盘切换。</summary>
    public IRelayCommand Command { get; }
}
