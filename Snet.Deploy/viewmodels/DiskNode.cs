using MaterialDesignThemes.Wpf;

namespace Snet.Deploy;

/// <summary>磁盘树的一行。物理盘与其下的分区、挂载点共享硬件信息，容量统计只取当前文件系统。</summary>
/// <param name="drive">父设备的只读硬件快照。</param>
/// <param name="volume">分区或挂载点。物理盘标题行为空。</param>
internal sealed class DiskNode(DiskDrive drive, DiskVolume? volume = null) : BindNotify
{
    /// <summary>采集到的物理盘。</summary>
    public DiskDrive Drive => drive;

    /// <summary>卷及其单个挂载点。</summary>
    public DiskVolume? Volume => volume;

    /// <summary>是否为设备标题。</summary>
    public bool IsDrive => Volume == null;

    /// <summary>是否可直接进入目录。</summary>
    public bool Mounted => Volume is { MountPoint: ['/', ..] };

    /// <summary>是否允许用户申请挂载此分区。</summary>
    public bool Mountable => Volume is { } item && VolumeMount.CanMount(item);

    /// <summary>当前浏览路径所在的挂载点。</summary>
    public bool Active
    {
        get => GetProperty(() => Active);
        set => SetProperty(() => Active, value);
    }

    /// <summary>在设备表中区分磁盘、已挂载和未挂载分区。</summary>
    public PackIconKind Icon => IsDrive ? PackIconKind.Harddisk :
        Mounted ? PackIconKind.FolderOpenOutline : PackIconKind.FolderOutline;

    /// <summary>只在有可靠类型时使用硬件类别标签。</summary>
    public string Kind => Drive.Kind is "Unknown" or "" ? Translate("未知", "Unknown") : Drive.Kind;

    /// <summary>显示真实设备名或可进入的完整挂载点。</summary>
    public string Label => !IsDrive ? Mounted ? Volume!.MountPoint : Volume!.Name :
        Drive.SystemDisk ? Translate("系统盘", "System") :
        Drive.Volumes.Any(item => item.MountPoint.StartsWith('/')) ? Translate("数据盘", "Data") : Translate("扩展盘", "Extra");

    /// <summary>右侧显示设备类型或挂载点剩余空间。</summary>
    public string Caption => IsDrive ? Kind : !Mounted ? Translate("未挂载", "Unmounted") :
        Volume!.Available is { } bytes ? FileBrowserViewModel.SizeText(bytes) + Translate(" 可用", " free") : "—";

    /// <summary>主机报告的产品型号，缺失时退回设备名。</summary>
    public string Model => string.IsNullOrWhiteSpace(Drive.Model) ? Drive.Name : Drive.Model;

    /// <summary>设备路径与总线接口。</summary>
    public string Device => string.IsNullOrWhiteSpace(Drive.Interface) ? Drive.Path : $"{Drive.Interface} · {Drive.Path}";

    /// <summary>总容量属于整块盘，即使选中的是分区也不变。</summary>
    public string Capacity => FileBrowserViewModel.SizeText(Drive.Size);

    /// <summary>机械盘转速，缺测不显示为零。</summary>
    public string Rotation => Drive.Rpm is > 0 ? $"{Drive.Rpm:N0} RPM" : "—";

    /// <summary>当前已知温度。</summary>
    public string Temperature => Drive.Temperature is { } value ? $"{value:0.#} °C" : "—";

    /// <summary>通电时长。</summary>
    public string Hours => Drive.PowerHours is { } value ? $"{value:N0} h" : "—";

    /// <summary>只有明确通过健康检查时才显示正常。</summary>
    public string Health => Drive.Healthy switch
    {
        true => Translate("正常", "Passed"),
        false => Translate("异常", "Failed"),
        _ => Translate("未知", "Unknown")
    };

    /// <summary>卷标识和文件系统格式。</summary>
    public string FileSystem => Volume == null ? Translate($"卷  {Drive.Volumes.Length}", $"Volumes  {Drive.Volumes.Length}") :
        Volume.Name + (Volume.FileSystem.Length > 0 ? " · " + Volume.FileSystem : "");

    /// <summary>挂载路径及访问模式或未挂载的容量信息。</summary>
    public string Location => Volume == null ? Drive.Path : Mounted ?
        Volume.MountPoint + (Volume.ReadOnly ? Translate(" · 只读", " · Read only") : "") :
        Caption + " · " + FileBrowserViewModel.SizeText(Volume.Size);

    /// <summary>是否有足够的文件系统用量数据绘制占比。</summary>
    public bool HasUsage => Mounted && Volume is { Total: > 0, Used: >= 0 };

    /// <summary>文件系统使用率，与物理设备大小无关。</summary>
    double Fraction => HasUsage ? Math.Clamp((double)Volume!.Used!.Value / Volume.Total!.Value, 0, 1) : 0;

    /// <summary>已用空间所占的比例。</summary>
    public GridLength UsedWidth => new(Fraction, GridUnitType.Star);

    /// <summary>容量条剩余部分。</summary>
    public GridLength RestWidth => new(1 - Fraction, GridUnitType.Star);

    /// <summary>文件系统已用和总量。</summary>
    public string Usage => HasUsage ? $"{FileBrowserViewModel.SizeText(Volume!.Used!.Value)} / {FileBrowserViewModel.SizeText(Volume.Total!.Value)}" : "";

    /// <summary>展示真实的使用率，不为未挂载分区虚构数据。</summary>
    public string Percent => HasUsage ? $"{Fraction * 100:0}%" : "";

    /// <summary>设备健康风险或挂载点空间紧张的提示。</summary>
    public string Warning
    {
        get
        {
            var issues = new List<string>();
            if (Drive.Healthy == false)
                issues.Add(Translate("SMART 异常", "SMART failed"));
            if (Drive.Temperature >= (Drive.Kind == "HDD" ? 55 : 70))
                issues.Add(Translate($"温度偏高 {Temperature}", $"High temperature {Temperature}"));
            if (Mounted && Volume is { Total: > 0, Available: >= 0 } && Volume.Available < Volume.Total * 0.1)
                issues.Add(Translate("可用空间不足 10%", "Less than 10% free"));
            return string.Join(" · ", issues);
        }
    }

    /// <summary>是否显示警告图标。</summary>
    public bool HasWarning => Warning.Length > 0;

    /// <summary>仅刷新界面文案，切换语言不会重新读取磁盘。</summary>
    public void RefreshLanguage() => OnPropertyChanged(string.Empty);

    /// <summary>鼠标悬停时提供完整信息，长路径不会丢失。</summary>
    public string Hint => string.Join("\n", new[] { Model + " · " + Capacity, Volume?.Path, FileSystem, Location, Warning,
        Translate("右键查看磁盘详情", "Right-click for disk details") }.Where(line => !string.IsNullOrEmpty(line)));

    /// <summary>允许用量和温度更新，但设备、文件系统、挂载点或写入资格改变就视作新选择。</summary>
    /// <param name="other">重新探测后的行。</param>
    /// <returns>是否仍是用户检查过的同一分区。</returns>
    public bool SameDevice(DiskNode? other) => other != null && Drive.Path == other.Drive.Path &&
        Drive.Size == other.Drive.Size && Drive.Model == other.Drive.Model &&
        Volume?.Path == other.Volume?.Path && Volume?.DeviceId == other.Volume?.DeviceId &&
        Volume?.Uuid == other.Volume?.Uuid && Volume?.FileSystem == other.Volume?.FileSystem &&
        Volume?.MountPoint == other.Volume?.MountPoint && Volume?.Size == other.Volume?.Size &&
        Volume?.CanMount == other.Volume?.CanMount && Volume?.ReadOnly == other.Volume?.ReadOnly;

    /// <summary>以路径段为界匹配最长挂载点，避免将 /data2 当作 /data 的子目录。</summary>
    /// <param name="nodes">当前主机磁盘行。</param>
    /// <param name="path">当前路径或已锁定的上传目标。</param>
    /// <returns>可匹配的最深挂载点。</returns>
    public static DiskNode? Resolve(IEnumerable<DiskNode> nodes, string path) =>
        nodes.Where(node => node.Mounted && (path == node.Label ||
            path.StartsWith(node.Label.TrimEnd('/') + "/", StringComparison.Ordinal))).MaxBy(node => node.Label.Length);
}
