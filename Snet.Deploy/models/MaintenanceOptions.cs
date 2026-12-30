namespace Snet.Deploy;

/// <summary>批次开始前冻结的参数，不保存任何主机凭据和命令正文。</summary>
internal sealed record MaintenanceOptions
{
    /// <summary>按指定顺序在每台主机执行的任务。</summary>
    public MaintenanceTask[] Tasks { get; init; } = [MaintenanceTask.SystemInfo];

    /// <summary>应用级操作明确指定的部署包，版本检查允许为空。</summary>
    public Guid PackageId { get; init; }

    /// <summary>当前命令库中的快捷命令标识。</summary>
    public Guid QuickCommandId { get; init; }

    /// <summary>日志起点，携带用户所在时区。</summary>
    public DateTimeOffset From { get; init; } = DateTimeOffset.Now.AddHours(-1);

    /// <summary>日志采集截止时刻。</summary>
    public DateTimeOffset To { get; init; } = DateTimeOffset.Now;

    /// <summary>每批最多并行的主机数量。</summary>
    public int Concurrency { get; init; } = 1;

    /// <summary>写入批次完成并验证后等待的秒数。</summary>
    public int IntervalSeconds { get; init; } = 10;

    /// <summary>单项任务的最长时间，包括建立连接和验证。</summary>
    public int TimeoutSeconds { get; init; } = 60;

    /// <summary>当前批次失败后不再启动下一批。</summary>
    public bool StopOnFailure { get; init; } = true;
}
