namespace Snet.Deploy;

/// <summary>以独立的确认清单展示全部目标与实际命令，关闭或取消一律不执行。</summary>
public partial class MaintenanceConfirmation : WindowBase
{
    /// <summary>绑定冻结的执行内容，使每个目标的服务名称、地址及权限都可核对。</summary>
    /// <param name="owner">运维窗口。</param>
    /// <param name="steps">准备阶段已展开的任务。</param>
    /// <param name="options">固定运维参数。</param>
    internal MaintenanceConfirmation(Window owner, IReadOnlyList<MaintenanceStep> steps, MaintenanceOptions options)
    {
        InitializeComponent();
        Owner = owner;
        Icon = owner.Icon;
        Title = App.Translate("核对批量运维清单");
        Width = Math.Min(860, SystemParameters.WorkArea.Width - 30);
        Height = Math.Min(600, SystemParameters.WorkArea.Height - 35);
        MinWidth = Math.Min(640, Width);
        MinHeight = Math.Min(400, Height);
        int count = steps.Select(step => step.Host.SessionId).Distinct().Count();
        int skipped = steps.Count(step => step.SkipReason.Length > 0);
        Summary.Text = App.Format("ServersRunSkippedParallelDelaySFormat", count, steps.Count - skipped, skipped, options.Concurrency, options.IntervalSeconds, options.TimeoutSeconds);
        PreviewList.ItemsSource = steps.Select(step => new
        {
            Server = $"{step.Target.Name} · {step.Target.User}@{step.Target.Host}:{step.Target.Port}",
            ActionIcon = MaintenanceTaskChoice.IconFor(step.Task),
            Action = MaintenanceEngine.Label(step.Task) +
                (step.PackageName.Length == 0 ? "" : $" · {step.PackageName} · {step.Target.Unit}") +
                (step.Template?.RequiresAdmin == true || MaintenanceEngine.IsServiceChange(step.Task) && !step.Target.UserService ? " · sudo" : ""),
            Skipped = step.SkipReason.Length > 0,
            Detail = step.SkipReason.Length == 0 ? step.Command : App.Format("SkipReasonFormat", step.SkipReason)
        }).ToArray();
        Confirm.Command = new RelayCommand(() => DialogResult = true);
    }
}
