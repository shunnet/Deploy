namespace Snet.Deploy;

/// <summary>批量运维的本机偏好和命名方案，打开窗口时不会自动加载上次的写入任务。</summary>
internal sealed record MaintenancePreferences
{
    /// <summary>默认单台执行，避免同一生产线的服务同时重启。</summary>
    public int Concurrency { get; init; } = 1;

    /// <summary>批次间隔秒数。</summary>
    public int IntervalSeconds { get; init; } = 10;

    /// <summary>单项超时秒数。</summary>
    public int TimeoutSeconds { get; init; } = 60;

    /// <summary>遇到失败时是否停止下一批。</summary>
    public bool StopOnFailure { get; init; } = true;

    /// <summary>按用户命名保存的任务组合。</summary>
    public MaintenancePlan[] Plans { get; init; } = [];

    /// <summary>拒绝重名、超量和非法配置，保留原文件用于恢复。</summary>
    public void Validate()
    {
        if (Concurrency is < 1 or > 12 || TimeoutSeconds is < 5 or > 600 || IntervalSeconds is < 0 or > 600
            || Plans is not { Length: <= 100 } || Plans.Any(item => item == null)
            || Plans.DistinctBy(item => item.Name, StringComparer.OrdinalIgnoreCase).Count() != Plans.Length)
            throw new InvalidDataException(Translate("本机运维配置无效或超过 100 个方案。", "Invalid preferences or more than 100 plans."));
        foreach (var item in Plans)
            item.Validate();
    }
}
