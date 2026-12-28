using Snet.Deploy;

/// <summary>离线核对磁盘拓扑、挂载入口、计数差分和可选数据降级。</summary>
internal static class DiskInventoryChecks
{
    /// <summary>使用不同 lsblk 版本的样本验证不依赖服务器的磁盘读取逻辑。</summary>
    /// <param name="check">测试宿主提供的断言及报告委托。</param>
    public static void Run(Action<bool, string> check)
    {
        const string sample = """
            {"readOnlyMounts":["/归档 目录"],"blockdevices":[
              {"type":"disk","name":"nvme0n1","kname":"nvme0n1","path":"/dev/nvme0n1","size":4096,"rota":false,"children":[
                {"type":"part","name":"nvme0n1p1","path":"/dev/nvme0n1p1","size":4000,"fstype":"LVM2_member","children":[
                  {"type":"lvm","name":"ubuntu-root","path":"/dev/mapper/ubuntu-root","mountpoint":"/","fstype":"ext4","size":3500}]}]},
              {"type":"disk","name":"sda","kname":"sda","path":"/dev/sda","size":"4096","tran":"sata","rota":"1",
               "model":"Example HDD ","rpm":5400,"temperature":36.5,"healthy":false,"hours":802,"children":[
                {"type":"part","name":"sda1","path":"/dev/sda1","mountpoints":["/data","/归档 目录"],"fstype":"ext4",
                 "fssize":"2000","fsused":800,"fsavail":"1100","size":2100},
                {"type":"part","name":"sda2","path":"/dev/sda2","mountpoints":[null],"fstype":"xfs","maj:min":"8:2",
                 "uuid":"11111111-1111-1111-1111-111111111111","size":1800}]},
              {"type":"disk","name":"sdb","kname":"sdb","path":"/dev/sdb","size":2048,"rota":0,"children":[
                {"type":"part","name":"sdb1","path":"/dev/sdb1","fstype":"ext4","maj:min":"8:17","mountpoints":[null],
                 "uuid":"22222222-2222-2222-2222-222222222222","size":1984}]},
              {"type":"disk","name":"sdc","kname":"sdc","path":"/dev/sdc","size":1024,"tran":"usb","rota":true},
              {"type":"disk","name":"vda","kname":"vda","path":"/dev/vda","size":1024,"rota":true,"mountpoint":"/srv","fstype":"ext4"},
              {"type":"loop","name":"loop0","kname":"loop0","path":"/dev/loop0","size":10}
            ]}
            """;
        var drives = DiskInventory.Parse(sample);
        check(drives.Length == 5 && drives[0] is { SystemDisk: true, Kind: "NVMe", Volumes.Length: 2 } &&
            drives[0].Volumes[1] is { Name: "ubuntu-root", MountPoint: "/", Total: null }, "disk inventory follows LVM to the root and ignores loops");
        check(drives[1] is { Model: "Example HDD", Kind: "HDD", Interface: "SATA", Rpm: 5400, Temperature: 36.5,
            Healthy: false, PowerHours: 802, Size: 4096 }, "optional SMART values and byte sizes preserve units");
        check(drives[1].Volumes is [{ MountPoint: "/data", Total: 2000, Used: 800, Available: 1100, ReadOnly: false },
            { MountPoint: "/归档 目录", ReadOnly: true }, { MountPoint: "", Available: null, CanMount: false }],
            "multiple mounts keep UTF-8 paths, per-mount read-only flags and reserved space");
        check(drives[2] is { Kind: "SSD", Healthy: null, Temperature: null, Volumes: [{ CanMount: true, Size: 1984 }] } &&
            drives[3] is { Kind: "USB", Volumes.Length: 0 } && drives[4] is { Kind: "Unknown", Volumes: [{ MountPoint: "/srv" }] },
            "offline volume, unpartitioned USB and whole-device virtual filesystem remain visible");
        var duplicated = DiskInventory.Parse(sample.Replace("11111111-1111-1111-1111-111111111111", "22222222-2222-2222-2222-222222222222"));
        check(!duplicated[2].Volumes[0].CanMount, "duplicate filesystem UUID blocks mounting");
        var invalid = false;
        try { DiskInventory.Parse("""{"blockdevices":[{"type":"disk"}]}"""); }
        catch (InvalidDataException) { invalid = true; }
        check(invalid, "missing physical device identity rejected");
        var candidates = DiskDemo.Create();
        var volume = candidates[1].Volumes[0];
        var data = new DiskNode(candidates[1], volume);
        check(data.SameDevice(new DiskNode(candidates[1] with { Temperature = 40 }, volume with { Available = 100 })) &&
            !data.SameDevice(new DiskNode(candidates[1], volume with { DeviceId = "8:2" })) &&
            !data.SameDevice(new DiskNode(candidates[1], volume with { ReadOnly = true })) &&
            !data.SameDevice(new DiskNode(candidates[1], volume with { MountPoint = "/other" })),
            "disk refresh retains selection only for unchanged device and mount identity");
        check(!data.HasWarning && new DiskNode(candidates[1] with { Temperature = 58 }).HasWarning &&
            new DiskNode(candidates[1] with { Healthy = false }).HasWarning &&
            new DiskNode(candidates[1], volume with { Available = 0 }).HasWarning &&
            !new DiskNode(candidates[2], candidates[2].Volumes[0]).HasUsage, "temperature, SMART, free space and unknown usage");
        var old = DiskInventory.ParseCounters("120.00\nsda 8:0 100 20")["sda"];
        var current = DiskInventory.ParseCounters("122.00\nsda 8:0 104 21\nsdb 8:16 -- 0");
        check(current.Count == 1 && current["sda"].RateSince(old) == (1024d, 256d),
            "remote monotonic interval and 512-byte kernel sectors determine I/O rates");
        check(old.RateSince(null).Read == null && old.RateSince(old).Read == null && current["sda"].RateSince(old with { DeviceId = "8:1" }).Write == null &&
            current["sda"].RateSince(old with { ReadSectors = 110 }).Read == null, "no false disk spikes after a counter reset, device change or missing baseline");
    }
}
