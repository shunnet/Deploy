namespace Snet.Deploy;

/// <summary>只在明确的离线预览中提供设备、分区和空间信息，不连接 SSH。</summary>
internal static class DiskDemo
{
    /// <summary>构造系统盘、包含两个挂载点的机械盘和未挂载的数据盘。</summary>
    /// <returns>用于中英文布局和交互测试的独立清单。</returns>
    public static DiskDrive[] Create() =>
    [
        new()
        {
            Name = "nvme0n1", Path = "/dev/nvme0n1", Kind = "NVMe", Interface = "PCIe", SystemDisk = true,
            Model = "Samsung SSD 980", Size = 512L << 30, Temperature = 41, Healthy = true, PowerHours = 4810,
            Volumes = [Mounted("nvme0n1p2", "259:2", "/", "ext4", 508, 380)]
        },
        new()
        {
            Name = "sda", Path = "/dev/sda", Model = "ST4000DM004", Interface = "SATA", Kind = "HDD",
            Size = 3726L << 30, Rpm = 5400, Temperature = 36, Healthy = true, PowerHours = 8426,
            Volumes = [Mounted("sda1", "8:1", "/data", "ext4", 2795, 1677), Mounted("sda2", "8:2", "/archive", "xfs", 931, 208)]
        },
        new()
        {
            Name = "sdb", Path = "/dev/sdb", Kind = "HDD", Interface = "SATA", Model = "ST2000DM008",
            Size = 1863L << 30, Rpm = 7200,
            Volumes = [new() { Name = "sdb1", Path = "/dev/sdb1", DeviceId = "8:17", Size = 1862L << 30,
                FileSystem = "ext4", Uuid = "93dc3c85-6bf8-4913-b443-f66dc137a995", CanMount = true }]
        }
    ];

    /// <summary>用 GiB 表示演示容量，转换成与采集结果一致的字节。</summary>
    /// <param name="name">分区名。</param>
    /// <param name="id">设备号。</param>
    /// <param name="mount">挂载点。</param>
    /// <param name="format">文件系统类型。</param>
    /// <param name="total">分区大小。</param>
    /// <param name="used">已用空间。</param>
    /// <returns>演示用的挂载点。</returns>
    static DiskVolume Mounted(string name, string id, string mount, string format, long total, long used) => new()
    {
        Name = name, Path = "/dev/" + name, DeviceId = id, FileSystem = format, MountPoint = mount,
        Size = total << 30, Total = total << 30, Used = used << 30, Available = (total - used) << 30
    };
}
