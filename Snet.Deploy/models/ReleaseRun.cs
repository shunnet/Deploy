using System.Text.Json.Serialization;

namespace Snet.Deploy;

/// <summary>一轮发布的有序范围，重试不会因搜索、翻页或后续新增关联扩大范围。</summary>
/// <param name="Id">本地发布单唯一编号。</param>
/// <param name="Started">创建时间（含偏移）。</param>
/// <param name="Mode">上传策略。</param>
/// <param name="Tasks">按原服务器、包顺序排列的子任务。</param>
internal sealed record ReleaseRun(Guid Id, DateTimeOffset Started, DeploymentMode Mode, ReleaseTask[] Tasks)
{
    /// <summary>有更新的记录无法核验时，仅允许浏览更早的发布单。</summary>
    [JsonIgnore]
    public bool HasHistoryGap { get; init; }

    /// <summary>尚未完成的主机与包数量。</summary>
    [JsonIgnore]
    public int Remaining => Tasks.Count(item => item.Stage != ReleaseStep.Completed);

    /// <summary>本地化的时间及任务数。</summary>
    [JsonIgnore]
    public string Title => $"{Started.LocalDateTime:yyyy-MM-dd HH:mm:ss}   ·   {Tasks.Length - Remaining}/{Tasks.Length}";

    /// <summary>根据当前工作区重新核对目标，不允许按重名的服务器、已改端口或替换过的主机执行。</summary>
    /// <param name="hosts">当前允许的项目范围。</param>
    /// <param name="packages">可用包。</param>
    /// <returns>保持原顺序的未完工目标。</returns>
    internal Target[] Resolve(IEnumerable<Target> hosts, IReadOnlyList<PackageProfile> packages)
    {
        if (HasHistoryGap) throw new InvalidOperationException(App.Translate("ReleaseHistoryGap"));
        var lookup = hosts.ToLookup(ReleaseTask.Identity);
        var byId = packages.ToDictionary(item => item.Id);
        var result = new List<Target>();
        foreach (var group in Tasks.GroupBy(item => item.Server))
        {
            foreach (var job in group.Where(item => item.Stage != ReleaseStep.Completed))
            {
                var matching = lookup[group.Key].Where(t => t.PackageIds.Contains(job.PackageId)).Take(2).ToArray();
                if (matching.Length != 1 || !byId.TryGetValue(job.PackageId, out var profile) ||
                    ReleaseTask.Create(matching[0], profile).Settings != job.Settings)
                    throw new InvalidOperationException(App.Format("ReleaseChangedFormat", job.Endpoint, job.Package));
                if (!result.Contains(matching[0], ReferenceEqualityComparer.Instance))
                    result.Add(matching[0]);
            }
        }
        return [.. result];
    }
}
