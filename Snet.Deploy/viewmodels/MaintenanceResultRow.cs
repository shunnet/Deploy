using MaterialDesignThemes.Wpf;

namespace Snet.Deploy;

/// <summary>运行结果在窗口中的本地化视图，不参与偏好或历史序列化。</summary>
/// <param name="Result">单项执行结果。</param>
internal sealed record MaintenanceResultRow(MaintenanceResult Result)
{
    /// <summary>执行目标的 SSH 地址。</summary>
    public string Address => $"{Result.Step.Host.Host}:{Result.Step.Host.Port}";

    /// <summary>结果行的设备名称。</summary>
    public string Name => Result.Step.Host.Name;

    /// <summary>可识别目标的名称及地址。</summary>
    public string Server => $"{Name} · {Address}";

    /// <summary>操作名称及实际关联的包。</summary>
    public string Action => MaintenanceEngine.Label(Result.Step.Task) +
        (Result.Step.PackageName.Length == 0 ? "" : " · " + Result.Step.PackageName);

    /// <summary>使用与运维任务区相同的操作图标。</summary>
    public PackIconKind ActionIcon => MaintenanceTaskChoice.IconFor(Result.Step.Task);

    /// <summary>服务器执行的净耗时。</summary>
    public string Duration => $"{Result.Duration.TotalSeconds:0.0} s";

    /// <summary>统一完成状态，未知项禁止自动重试。</summary>
    public string State => Result.Status switch
    {
        "success" => Translate("成功", "Passed"),
        "failed" => Translate("失败", "Failed"),
        "skipped" => Translate("已跳过", "Skipped"),
        "canceled" => Translate("已取消", "Canceled"),
        _ => Translate("待核对", "Unknown")
    };

    /// <summary>与执行日志一致的完成时间，不随选中或刷新改变。</summary>
    public string Time => Result.CompletedAt.ToString("HH:mm:ss");

    /// <summary>按终态选择主页的高亮级别，结果未知时提示人工核对。</summary>
    string Category => Result.Status switch
    {
        "success" => "Info",
        "failed" => "Error",
        _ => "Warn"
    };

    /// <summary>滚动日志只显示目标与执行摘要，不重复展开命令输出。</summary>
    public string Summary => ActivityLog.Format(Category, Result.CompletedAt, $"{Name} · {Action} · {State} · {Duration}");

    /// <summary>选中单项后显示带时间的终态及可复制的完整脱敏输出，保留原有缩进。</summary>
    public string Detail => ActivityLog.Format(Category, Result.CompletedAt, $"{Server} · {State}") +
        Environment.NewLine + $"{Action} · {Duration}" + Environment.NewLine + Result.Output;
}
