using System.Globalization;
using System.Text.Json;

namespace Snet.Deploy;

/// <summary>通过磁盘页专用 SSH 会话读取设备快照，实时采样只查询内核累计计数。</summary>
internal static class DiskInventory
{
    private static readonly JsonDocumentOptions options = new() { AllowDuplicateProperties = false, MaxDepth = 64 };

    /// <summary>一次获取整盘、分区、逻辑卷和可读的硬件信息，使用普通用户权限。</summary>
    /// <param name="remote">由调用方验证并持有的磁盘命令通道。</param>
    /// <param name="token">服务器切换或离开磁盘页时取消。</param>
    /// <returns>保留设备归属的快照列表。</returns>
    public static async Task<DiskDrive[]> ReadAsync(Remote remote, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        string json = await remote.RunAsync(Remote.Script("disks"), token, 18).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        return Parse(json);
    }

    /// <summary>从远端一次读取运行时间和每个设备的累计读写计数，不调用 lsblk 或 SMART。</summary>
    /// <param name="remote">磁盘页专属且已通过认证的命令通道。</param>
    /// <param name="token">磁盘监控取消令牌。</param>
    /// <returns>按内核设备名索引的计数快照。</returns>
    public static async Task<Dictionary<string, DiskCounters>> SampleAsync(Remote remote, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        const string command = "LC_ALL=C /usr/bin/awk 'NR==1 {print $1; next} NF>=10 && $3 !~ /^(loop|ram|zram)[0-9]+$/ {print $3,$1 \":\" $2,$6,$10}' /proc/uptime /proc/diskstats";
        string sample = await remote.RunAsync(command, token, 6).ConfigureAwait(false);
        return ParseCounters(sample);
    }

    /// <summary>解析内核运行秒数和主次设备号，忽略采样期间被移除或数据不完整的设备。</summary>
    /// <param name="sample">首行为运行秒数，之后每行包含设备名、主次设备号、读写扇区计数。</param>
    /// <returns>本次可用的累计计数。</returns>
    internal static Dictionary<string, DiskCounters> ParseCounters(string sample)
    {
        using var reader = new StringReader(sample);
        if (!double.TryParse(reader.ReadLine(), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var uptime) ||
            uptime < 0 || !double.IsFinite(uptime))
            throw new InvalidDataException(Translate("无法读取磁盘采样时间。", "Disk sampling time unavailable."));
        var counters = new Dictionary<string, DiskCounters>(StringComparer.Ordinal);
        while (reader.ReadLine() is { } line)
        {
            var fields = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (fields.Length == 4 && long.TryParse(fields[2], NumberStyles.None, CultureInfo.InvariantCulture, out long read) &&
                long.TryParse(fields[3], NumberStyles.None, CultureInfo.InvariantCulture, out long written))
                counters[fields[0]] = new DiskCounters(fields[1], uptime, read, written);
        }
        return counters;
    }

    /// <summary>解析 lsblk 的设备树，按物理盘归组，多重挂载保留各个入口。</summary>
    /// <param name="json">包含可选 SMART 指标和只读挂载信息的清单。</param>
    /// <returns>已验证基本字段的整盘快照。</returns>
    internal static DiskDrive[] Parse(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json, options);
            var root = document.RootElement;
            var readOnly = root.TryGetProperty("readOnlyMounts", out var mounts)
                ? mounts.EnumerateArray().Select(item => item.GetString() ?? "").ToHashSet(StringComparer.Ordinal) : [];
            var devices = root.GetProperty("blockdevices").EnumerateArray().ToArray();
            var copies = devices.SelectMany(Flatten).Select(item => Text(item, "uuid")).Where(uuid => uuid != "")
                .CountBy(uuid => uuid, StringComparer.OrdinalIgnoreCase).ToDictionary(StringComparer.OrdinalIgnoreCase);
            var drives = devices.Where(disk => Text(disk, "type") == "disk")
                .Where(disk => !Text(disk, "kname").StartsWith("zram", StringComparison.Ordinal))
                .Select(disk => ReadDrive(disk, readOnly, copies)).ToArray();
            if (drives.Any(disk => disk.Name == "" || !disk.Path.StartsWith("/dev/", StringComparison.Ordinal)) ||
                drives.DistinctBy(disk => disk.Name).Count() != drives.Length)
                throw new FormatException();
            return drives;
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or FormatException or KeyNotFoundException)
        {
            throw new InvalidDataException(Translate("磁盘信息不完整，请刷新后重试。", "Incomplete disk inventory. Refresh to retry."));
        }
    }

    /// <summary>在所属物理盘下展开分区、逻辑卷和加密映射设备。</summary>
    /// <param name="node">当前块设备。</param>
    /// <returns>包含本节点和后代的前序序列。</returns>
    private static IEnumerable<JsonElement> Flatten(JsonElement node)
    {
        yield return node;
        if (node.TryGetProperty("children", out var children))
            foreach (var child in children.EnumerateArray().SelectMany(Flatten))
                yield return child;
    }

    /// <summary>保留未分区设备、整盘文件系统和多层分区。仅开放无占用的普通分区申请挂载。</summary>
    /// <param name="disk">设备树中的整盘节点。</param>
    /// <param name="readOnly">内核报告的只读挂载点。</param>
    /// <param name="copies">各文件系统 UUID 的出现次数，克隆盘存在歧义时不提供挂载。</param>
    /// <returns>单块磁盘及其可见分区。</returns>
    private static DiskDrive ReadDrive(JsonElement disk, HashSet<string> readOnly, Dictionary<string, int> copies)
    {
        var nodes = Flatten(disk).ToArray();
        var volumes = nodes.SelectMany(node => ReadVolumes(node, readOnly)).DistinctBy(volume => (volume.Path, volume.MountPoint)).ToArray();
        bool system = volumes.Any(volume => volume.MountPoint is "/" or "/boot" or "/boot/efi" or "/usr" or "/var" ||
            volume.FileSystem == "swap");
        if (!system && Text(disk, "fstype") == "" &&
            nodes.Skip(1).All(node => Text(node, "type") == "part" && !node.TryGetProperty("children", out _)) &&
            nodes.All(node => !MountPoints(node).Any()))
        {
            for (int i = 0; i < volumes.Length; i++)
            {
                var volume = volumes[i];
                if (VolumeMount.HasValidIdentity(volume) && copies.GetValueOrDefault(volume.Uuid) == 1)
                    volumes[i] = volume with { CanMount = true, ReadOnly = volume.ReadOnly || Flag(disk, "ro") == true };
            }
        }
        string name = Text(disk, "kname");
        string bus = Text(disk, "tran").ToUpperInvariant();
        string model = Text(disk, "model").Trim();
        long? rpm = Number(disk, "rpm");
        return new DiskDrive
        {
            Name = name, Path = Text(disk, "path"), Model = model, Interface = bus == "NVME" ? "NVMe" : bus,
            Size = Number(disk, "size") ?? 0, SystemDisk = system, Volumes = volumes,
            Kind = MediaType(name, bus, model, rpm, Flag(disk, "rota")),
            Rpm = rpm is > 0 and <= 100000 ? (int)rpm : null,
            PowerHours = Number(disk, "hours"), Healthy = Flag(disk, "healthy"),
            Temperature = double.TryParse(Text(disk, "temperature"), NumberStyles.Float, CultureInfo.InvariantCulture, out double temp)
                && temp is >= -60 and <= 200 ? temp : null
        };
    }

    /// <summary>区分介质与总线。虚拟盘和没有转速证据的 USB 桥接设备不使用旋转标志推断介质。</summary>
    /// <param name="name">内核设备名。</param>
    /// <param name="bus">传输协议或接口。</param>
    /// <param name="model">设备型号。</param>
    /// <param name="rpm">可选 SMART 转速，零表示非旋转介质。</param>
    /// <param name="rotational">内核是否将设备标为旋转盘。</param>
    /// <returns>磁盘类别代码。</returns>
    private static string MediaType(string name, string bus, string model, long? rpm, bool? rotational)
    {
        if (bus == "NVME" || name.StartsWith("nvme", StringComparison.Ordinal))
            return "NVMe";
        if (rpm is > 0 and <= 100000)
            return "HDD";
        if (rpm == 0)
            return "SSD";
        if (bus == "USB")
            return "USB";
        if (name.StartsWith("vd", StringComparison.Ordinal) || name.StartsWith("xvd", StringComparison.Ordinal) ||
            model.Contains("virtual", StringComparison.OrdinalIgnoreCase) || model.Contains("QEMU", StringComparison.OrdinalIgnoreCase) ||
            model.Contains("RAID", StringComparison.OrdinalIgnoreCase))
            return "Unknown";
        return rotational switch { true => "HDD", false => "SSD", _ => "Unknown" };
    }

    /// <summary>转换同一设备上的各个挂载点，不把缺失的文件系统用量当作零。</summary>
    /// <param name="node">整盘、分区或逻辑卷节点。</param>
    /// <param name="readOnly">只读挂载点集合。</param>
    /// <returns>每个有效挂载点一条记录，未挂载的分区保留一条无路径记录。</returns>
    private static IEnumerable<DiskVolume> ReadVolumes(JsonElement node, HashSet<string> readOnly)
    {
        string fs = Text(node, "fstype");
        string[] paths = MountPoints(node).Where(path => path.StartsWith('/') && !path.Any(char.IsControl)).ToArray();
        if (paths.Length == 0 && fs == "" && Text(node, "type") == "disk")
            yield break;
        foreach (string path in paths.DefaultIfEmpty(""))
        {
            yield return new DiskVolume
            {
                Name = Text(node, "name"), Path = Text(node, "path"), DeviceId = Text(node, "maj:min"),
                Uuid = Text(node, "uuid"), FileSystem = fs, MountPoint = path,
                Size = Number(node, "size") ?? 0, ReadOnly = Flag(node, "ro") == true || readOnly.Contains(path),
                Total = path == "" ? null : Number(node, "fssize"),
                Available = path == "" ? null : Number(node, "fsavail"),
                Used = path == "" ? null : Number(node, "fsused")
            };
        }
    }

    /// <summary>兼容新旧版 lsblk 的单个挂载点和挂载点数组，保留交换标记用于禁止挂载。</summary>
    /// <param name="node">块设备节点。</param>
    /// <returns>所有非空挂载标记。</returns>
    private static IEnumerable<string> MountPoints(JsonElement node)
    {
        if (node.TryGetProperty("mountpoints", out var paths) && paths.ValueKind == JsonValueKind.Array)
            return paths.EnumerateArray().Select(item => item.GetString() ?? "").Where(path => path != "");
        string single = Text(node, "mountpoint");
        return single == "" ? [] : [single];
    }

    /// <summary>统一读取可选的数字、字符串和布尔标量。</summary>
    /// <param name="item">JSON 设备节点。</param>
    /// <param name="key">字段名称。</param>
    /// <returns>字段的原始文本，空值或缺失返回空字符串。</returns>
    private static string Text(JsonElement item, string key) => item.TryGetProperty(key, out var value) ? value.ToString() : "";

    /// <summary>读取非负字节数或累计值，拒绝越界和负数。</summary>
    /// <param name="item">JSON 设备节点。</param>
    /// <param name="key">数值字段名。</param>
    /// <returns>合法值，无法读取时为空。</returns>
    private static long? Number(JsonElement item, string key) =>
        long.TryParse(Text(item, key), NumberStyles.None, CultureInfo.InvariantCulture, out var number) ? number : null;

    /// <summary>兼容 lsblk 版本间的布尔型和整数型标志位。</summary>
    /// <param name="item">JSON 设备节点。</param>
    /// <param name="key">标志字段名。</param>
    /// <returns>识别出的标志，未知时为空。</returns>
    private static bool? Flag(JsonElement item, string key) => Text(item, key) switch
    {
        "True" or "true" or "1" => true, "False" or "false" or "0" => false, _ => null
    };
}
