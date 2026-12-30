using System.Text.Json.Serialization;

namespace Snet.Deploy;

/// <summary>已结束的任务批次。历史只包含时间、任务类别、设备数和各状态计数。</summary>
/// <param name="Time">批次结束时间。</param>
/// <param name="Tasks">本次执行的任务类别。</param>
/// <param name="Hosts">涉及的设备数量。</param>
/// <param name="Success">成功项数。</param>
/// <param name="Failed">失败项数。</param>
/// <param name="Skipped">跳过项数。</param>
/// <param name="Canceled">取消项数。</param>
/// <param name="Unknown">状态需人工复核的项数。</param>
internal sealed record MaintenanceSummary(DateTimeOffset Time, MaintenanceTask[] Tasks, int Hosts,
    int Success, int Failed, int Skipped, int Canceled, int Unknown)
{
    /// <summary>按最严重的终态突出显示批次，历史文件只保存原始统计。</summary>
    string Category => Failed > 0 ? "Error" : Unknown + Canceled + Skipped > 0 ? "Warn" : "Info";

    /// <summary>历史摘要带完整本地日期和结束时间，便于区分不同日期的批次。</summary>
    [JsonIgnore] public string Description => $"[ {Category} ] {Time.LocalDateTime:yyyy-MM-dd HH:mm:ss} : " +
        Translate($"{Hosts} 台", $"{Hosts} servers") + "    " + string.Join(" · ", Tasks.Select(MaintenanceEngine.Label)) +
        Environment.NewLine + Format(Success, Failed, Skipped, Canceled, Unknown);

    /// <summary>将活动窗口内的结果汇总为不含服务器身份、命令和输出的计数。</summary>
    /// <param name="results">本次运行所有完成的结果。</param>
    /// <returns>可写入本机历史的最小化数据。</returns>
    internal static MaintenanceSummary Create(IReadOnlyList<MaintenanceResult> results)
    {
        int success = results.Count(row => row.Status == "success");
        int failed = results.Count(row => row.Status == "failed");
        int skipped = results.Count(row => row.Status == "skipped");
        int canceled = results.Count(row => row.Status == "canceled");
        return new(DateTimeOffset.Now, results.Select(row => row.Step.Task).Distinct().ToArray(),
            results.Select(row => row.Step.Host.SessionId).Distinct().Count(), success, failed, skipped, canceled,
            results.Count - success - failed - skipped - canceled);
    }

    /// <summary>在执行进度与历史记录中显示一致的分类统计。</summary>
    /// <param name="success">成功数。</param>
    /// <param name="failed">失败数。</param>
    /// <param name="skipped">跳过数。</param>
    /// <param name="canceled">取消数。</param>
    /// <param name="unknown">未知数。</param>
    /// <returns>本地化状态摘要。</returns>
    internal static string Format(int success, int failed, int skipped, int canceled, int unknown) =>
        Translate($"成功 {success} · 失败 {failed} · 跳过 {skipped} · 取消 {canceled} · 待核对 {unknown}",
            $"{success} passed · {failed} failed · {skipped} skipped · {canceled} canceled · {unknown} unknown");
}
