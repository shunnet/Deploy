namespace Snet.Deploy;

/// <summary>一台服务器当前及上一版本，额外保留当前入口库的内容摘要。</summary>
/// <param name="Current">当前版本。</param>
/// <param name="Previous">可回滚版本。</param>
/// <param name="Digest">入口文件 SHA256，无法读取时为空。</param>
internal sealed record MaintenanceVersion(ReleaseRecord Current, ReleaseRecord Previous, string Digest)
{
    /// <summary>解析旧版四行记录或带实际入口文件摘要的五行记录。</summary>
    /// <param name="raw">受共享部署锁保护的脚本结果。</param>
    /// <returns>验证后的可比较信息。</returns>
    internal static MaintenanceVersion Parse(string raw)
    {
        var rows = raw.ReplaceLineEndings("\n").Split('\n');
        if (rows.Length is not (4 or 5) || rows.Length == 5 && rows[4] != "-" && (rows[4].Length != 64 || !rows[4].All(char.IsAsciiHexDigit)))
            throw new InvalidDataException(Translate("版本摘要异常", "Invalid release digest"));
        var slots = ReleaseRecord.Parse(string.Join('\n', rows.Take(4)));
        if (slots.Any(slot => slot.Version.Length > 0 && !Target.ValidVersion(slot.Version)))
            throw new InvalidDataException(Translate("版本标识异常", "Invalid release number"));
        return new(slots[0], slots[1], rows.Length == 5 && rows[4] != "-" ? rows[4] : "");
    }

    /// <summary>汇总有可比数据的包，单机、缺失记录或缺少摘要一律不能作为内容一致的证据。</summary>
    /// <param name="results">当前批次全部结果。</param>
    /// <returns>按包标识组织的比对结论。</returns>
    internal static Dictionary<Guid, string> Compare(IEnumerable<MaintenanceResult> results)
    {
        var summary = new Dictionary<Guid, string>();
        foreach (var group in results.Where(r => r.Step.Task == MaintenanceTask.Versions).GroupBy(r => r.Step.Target.ActivePackageId))
        {
            var versions = group.Where(r => r.Status == "success" && r.Release?.Current.HasRelease == true)
                .Select(r => r.Release!).ToArray();
            var distinct = versions.Select(v => v.Current.Version).Where(value => value != "").Distinct().Count();
            var hashes = versions.Select(v => v.Digest).Where(value => value != "").Distinct().Count();
            bool complete = versions.Length == group.Count() && versions.All(v => v.Current.Version != "" && v.Digest != "");
            summary[group.Key] = distinct > 1 ? Translate("版本号不同", "Different versions")
                : hashes > 1 ? Translate("入口文件内容不同", "Different entry binaries")
                : !complete ? Translate("比对数据不完整", "Incomplete comparison")
                : versions.Length < 2 ? Translate("单台记录", "One server")
                : Translate("版本号和入口文件一致", "Matching versions and entry binaries");
        }
        return summary;
    }
}
