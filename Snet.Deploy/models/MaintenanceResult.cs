namespace Snet.Deploy;

/// <summary>单项运维结果，导出时仅选择无凭据字段。</summary>
/// <param name="Step">工作项。</param>
/// <param name="Status">终态，写入请求中断且无法确定远端状态时标记 unknown。</param>
/// <param name="Output">经过脱敏和长度限制的输出。</param>
/// <param name="Duration">执行耗时。</param>
internal sealed record MaintenanceResult(MaintenanceStep Step, string Status, string Output, TimeSpan Duration)
{
    /// <summary>任务产生终态的本地时间，追加版本比对结论时保留原时间。</summary>
    internal DateTimeOffset CompletedAt { get; init; } = DateTimeOffset.Now;

    /// <summary>仅版本核对任务提供结构化记录。</summary>
    internal MaintenanceVersion? Release { get; init; }
}
