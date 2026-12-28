namespace Snet.Deploy;

/// <summary>Ubuntu 整盘及其分区快照。没有权限或硬件不支持的健康字段保持空值。</summary>
internal sealed record DiskDrive
{
    /// <summary>内核块设备名，用于关联磁盘 I/O 计数。</summary>
    public string Name { get; init; } = "";

    /// <summary>整盘的绝对设备路径。</summary>
    public string Path { get; init; } = "";

    /// <summary>设备报告的型号。</summary>
    public string Model { get; init; } = "";

    /// <summary>传输接口，例如 SATA、USB 或 NVMe。</summary>
    public string Interface { get; init; } = "";

    /// <summary>根据接口、转速与旋转标志识别的介质类型，无法确定时为 Unknown。</summary>
    public string Kind { get; init; } = "Unknown";

    /// <summary>整盘字节数，不累加逻辑卷或重复挂载。</summary>
    public long Size { get; init; }

    /// <summary>是否承载系统目录或交换分区。</summary>
    public bool SystemDisk { get; init; }

    /// <summary>机械盘报告的每分钟转数。</summary>
    public int? Rpm { get; init; }

    /// <summary>设备报告的当前温度，单位为摄氏度。</summary>
    public double? Temperature { get; init; }

    /// <summary>SMART 整体健康检查是否通过，未取得结果时为空。</summary>
    public bool? Healthy { get; init; }

    /// <summary>硬盘累计通电小时数。</summary>
    public long? PowerHours { get; init; }

    /// <summary>该盘上的分区、逻辑卷及各自挂载位置，裸盘可为空。</summary>
    public DiskVolume[] Volumes { get; init; } = [];
}
