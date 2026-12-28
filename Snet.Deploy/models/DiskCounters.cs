namespace Snet.Deploy;

/// <summary>Linux 内核自启动以来的读写累计计数。</summary>
/// <param name="DeviceId">主、次设备号，用于排除同名设备替换后的数据。</param>
/// <param name="UptimeSeconds">远端单调运行秒数，与本机时间和网络往返延迟无关。</param>
/// <param name="ReadSectors">累计读取的 512 字节扇区数。</param>
/// <param name="WriteSectors">累计写入的 512 字节扇区数。</param>
internal sealed record DiskCounters(string DeviceId, double UptimeSeconds, long ReadSectors, long WriteSectors)
{
    /// <summary>根据两次采样计算实际字节速率，首样、重启或计数回退时不产生伪数据。</summary>
    /// <param name="previous">同名设备上一次的有效采样。</param>
    /// <returns>读取与写入字节数每秒，缺少有效区间时均为空。</returns>
    public (double? Read, double? Write) RateSince(DiskCounters? previous)
    {
        if (previous == null || DeviceId != previous.DeviceId || UptimeSeconds <= previous.UptimeSeconds ||
            ReadSectors < previous.ReadSectors || WriteSectors < previous.WriteSectors)
            return (null, null);
        double scale = 512d / (UptimeSeconds - previous.UptimeSeconds);
        return ((ReadSectors - previous.ReadSectors) * scale, (WriteSectors - previous.WriteSectors) * scale);
    }
}
