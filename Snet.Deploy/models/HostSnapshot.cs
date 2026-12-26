namespace Snet.Deploy;

/// <summary>通过一次 SSH 命令获得的系统信息和资源样本，不保存到配置文件。</summary>
/// <param name="Host">远端主机名。</param>
/// <param name="SystemName">发行版及版本。</param>
/// <param name="Kernel">Linux 内核版本。</param>
/// <param name="Architecture">硬件架构。</param>
/// <param name="Processor">处理器型号。</param>
/// <param name="Cores">系统报告的处理器核心数。</param>
/// <param name="Threads">在线逻辑处理器数。</param>
/// <param name="Uptime">系统运行时长。</param>
/// <param name="Reading">同一轮采集的资源使用情况。</param>
public sealed record HostSnapshot(string Host, string SystemName, string Kernel, string Architecture,
    string Processor, int? Cores, int? Threads, TimeSpan? Uptime, Sample Reading)
{
    /// <summary>按固定行读取系统信息，缺少可选硬件字段时仍保留其他读数。</summary>
    /// <param name="raw">快照与采样脚本的合并输出。</param>
    /// <returns>同一时刻的系统信息和资源数据。</returns>
    public static HostSnapshot Parse(string raw)
    {
        var rows = raw.ReplaceLineEndings("\n").Split('\n', 9);
        if (rows.Length != 9 || !rows[8].Contains('\n'))
            throw new InvalidDataException(Translate("系统快照数据不完整", "Incomplete system snapshot"));
        static int? Count(string value) => int.TryParse(value, out var count) && count > 0 ? count : null;
        return new(rows[0], rows[1], rows[2], rows[3], rows[4], Count(rows[5]), Count(rows[6]),
            int.TryParse(rows[7], out var seconds) && seconds >= 0 ? TimeSpan.FromSeconds(seconds) : null,
            Sample.Parse(rows[8]));
    }
}
