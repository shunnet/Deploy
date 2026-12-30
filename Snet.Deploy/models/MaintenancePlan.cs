namespace Snet.Deploy;

/// <summary>只保存可重复使用的任务和策略。目标设备每次都必须重新勾选。</summary>
/// <param name="Name">运维方案名称。</param>
/// <param name="Options">任务模板，引用部署包和快捷命令的稳定标识。</param>
/// <param name="Range">日志时间范围序号，自定义时保留绝对时间。</param>
internal sealed record MaintenancePlan(string Name, MaintenanceOptions Options, int Range)
{
    /// <summary>校验从磁盘读取的方案，拒绝未知任务和超限参数。</summary>
    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(Name) || Name.Length > 64 || Name.Any(char.IsControl)
            || Options == null || Options.Tasks is not { Length: > 0 and <= 32 } tasks
            || tasks.Any(task => !Enum.IsDefined(task)) || tasks.Distinct().Count() != tasks.Length
            || Options.Concurrency is < 1 or > 12 || Options.TimeoutSeconds is < 5 or > 600
            || Options.IntervalSeconds is < 0 or > 600 || Range is < 0 or > 3)
            throw new InvalidDataException(Translate("运维方案无效，请核对任务和执行参数。", "Invalid maintenance plan. Check tasks and limits."));
    }
}
