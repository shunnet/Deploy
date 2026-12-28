namespace Snet.Deploy;

/// <summary>分区或逻辑卷的一处挂载，未挂载时仍保留设备容量和标识。</summary>
internal sealed record DiskVolume
{
    /// <summary>卷名，例如 sda1 或 LVM 逻辑卷名。</summary>
    public string Name { get; init; } = "";

    /// <summary>卷的绝对设备路径。</summary>
    public string Path { get; init; } = "";

    /// <summary>内核主、次设备号，用于挂载前重新核对设备身份。</summary>
    public string DeviceId { get; init; } = "";

    /// <summary>文件系统唯一标识，缺失时不允许发起挂载。</summary>
    public string Uuid { get; init; } = "";

    /// <summary>文件系统或卷成员类型。</summary>
    public string FileSystem { get; init; } = "";

    /// <summary>已挂载的 Ubuntu 绝对路径，未挂载时为空。</summary>
    public string MountPoint { get; init; } = "";

    /// <summary>卷本身的字节数，不等同于文件系统容量。</summary>
    public long Size { get; init; }

    /// <summary>文件系统总容量，未挂载或无法读取时为空。</summary>
    public long? Total { get; init; }

    /// <summary>非特权用户的可用字节数，已扣除文件系统保留空间。</summary>
    public long? Available { get; init; }

    /// <summary>实际使用字节数，不将预留空间计为已用。</summary>
    public long? Used { get; init; }

    /// <summary>本次清单允许申请挂载，实际操作前仍需在服务器复核。</summary>
    public bool CanMount { get; init; }

    /// <summary>块设备或当前挂载点是否只读。</summary>
    public bool ReadOnly { get; init; }
}
