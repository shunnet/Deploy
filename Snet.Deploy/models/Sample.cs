using System.Globalization;

namespace Snet.Deploy;

/// <summary>
/// 同一采样周期的 CPU、内存、根分区和显卡指标。
/// </summary>
/// <param name="Cpu">CPU 使用百分比。</param>
/// <param name="Ram">内存使用百分比。</param>
/// <param name="Total">总容量 GiB。</param>
/// <param name="Disk">根分区已用量与总容量。</param>
/// <param name="Gpus">显卡指标列表。</param>
/// <param name="At">本机收到样本的时间。</param>
public record Sample(double Cpu, double Ram, double Total, string Disk, List<Card> Gpus, DateTime At)
{
    /// <summary>显卡采集状态，不影响本帧 CPU、内存和磁盘指标。</summary>
    public string GpuIssue { get; init; } = "";

    /// <summary>保留不可用的字段为空值，禁止将缺失读数当成零。</summary>
    /// <param name="text">驱动返回的单个指标。</param>
    /// <returns>有效的非负读数，缺测时为空。</returns>
    static double? Reading(string text) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && double.IsFinite(value) && value >= 0 ? value : null;

    /// <summary>
    /// 解析系统和显卡采样文本，保留无显卡时的系统指标。
    /// </summary>
    /// <param name="raw">远程监控脚本的标准输出。</param>
    /// <returns>当前周期的资源样本。</returns>
    public static Sample Parse(string raw)
    {
        var rows = raw.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var mem = rows[0].Split(' ');
        var fs = rows[1].Split(' ');
        // 按远端 LC_ALL=C 的小数点格式解析，避免受界面语言影响。
        static double Num(string s) => double.Parse(s, CultureInfo.InvariantCulture);
        List<Card> cards = [];
        string issue = "";
        foreach (var line in rows.Skip(2))
        {
            if (line.StartsWith("gpu-error:", StringComparison.Ordinal))
            {
                issue = line["gpu-error:".Length..];
                continue;
            }
            var fields = line.Split(',', StringSplitOptions.TrimEntries);
            if (fields.Length < 6 || !int.TryParse(fields[0], out int index))
            {
                issue = "invalid";
                continue;
            }
            string uuid = fields.Length >= 7 && fields[1].StartsWith("GPU-", StringComparison.OrdinalIgnoreCase) ? fields[1] : "";
            var name = string.Join(", ", fields[(uuid.Length == 0 ? 1 : 2)..^4]).Trim('"');
            var load = Reading(fields[^4]);
            var used = Reading(fields[^3]);
            var total = Reading(fields[^2]);
            var temp = Reading(fields[^1]);
            if (load == null || used == null || total is null or 0 || temp == null)
                issue = "partial";
            cards.Add(new($"GPU {index} · {name}", load, (used ?? double.NaN) / 1024,
                (total ?? double.NaN) / 1024, temp == null ? "" : fields[^1]) { Uuid = uuid });
        }
        return new(Num(mem[0]), Num(mem[1]), Num(mem[2]), $"{Num(fs[0]) / 1048576:F1} / {Num(fs[1]) / 1048576:F1} GiB", cards, DateTime.Now) { GpuIssue = issue };
    }
}
