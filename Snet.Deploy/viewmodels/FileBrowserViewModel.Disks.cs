using System.Net.Sockets;
using Renci.SshNet.Common;
using Renci.SshNet.Messages.Transport;

namespace Snet.Deploy;

/// <summary>磁盘清单和只在详情展开期间采集的物理设备速率。与目录、上传通道独立。</summary>
internal sealed partial class FileBrowserViewModel
{
    readonly SemaphoreSlim diskSlot = new(1, 1);
    UiCancellation? diskRead;
    HashSet<string> diskWarnings = [];
    DiskNode? activeDisk;
    bool listingNewer;
    bool diskLoading;
    bool diskFailed;
    int detailVersion;

    /// <summary>按物理盘及卷顺序平铺的虚拟化列表。</summary>
    public DiskNode[] DiskRows { get; private set; } = [];

    /// <summary>显示磁盘导航，切换时不改变当前目录。</summary>
    public bool ShowDisks => Group == "disks";

    /// <summary>上传时显示已锁定的目标分区，空闲时跟随选中目录。</summary>
    public DiskNode? TargetDisk => DiskCurrent ? DiskNode.Resolve(DiskRows, TargetPath) : null;

    /// <summary>只有本服务器最近一次清单读取成功时，才可用已有行定位目标或发起挂载。</summary>
    public bool DiskCurrent => !diskFailed && DiskRows.Length > 0;

    /// <summary>保留的旧行仅用于对照，列表与详情应同步提示过期。</summary>
    public bool DiskStale => diskFailed && DiskRows.Length > 0;

    /// <summary>区分尚未读取、成功但没有设备，以及保留旧快照的故障状态。</summary>
    public string DiskStatus => (diskFailed, diskLoading, DiskRows.Length > 0) switch
    {
        (true, true, true) => Translate("数据已过时，正在重试…", "Outdated data. Retrying…"),
        (true, false, true) => Translate("数据已过时，请刷新", "Outdated data. Refresh to retry."),
        (true, true, false) => Translate("读取失败，正在重试…", "Read failed. Retrying…"),
        (true, false, false) => Translate("无法读取磁盘，请刷新", "Cannot read disks. Refresh to retry."),
        (false, true, false) => Translate("正在读取磁盘…", "Loading disks…"),
        (false, false, false) => Translate("未发现磁盘", "No disks found"),
        _ => ""
    };

    /// <summary>用于详情面板的独立选择，不能隐式改变上传路径。</summary>
    public DiskNode? Detail
    {
        get => GetProperty(() => Detail);
        private set
        {
            bool same = Detail?.SameDevice(value) == true;
            SetProperty(() => Detail, value);
            OnPropertyChanged(nameof(ShowDetail));
            if (same)
                return;
            detailVersion++;
            WritableMount = false;
            DiskRates = "—";
        }
    }

    /// <summary>是否已打开详情。</summary>
    public bool ShowDetail => Detail != null;

    /// <summary>当前设备在两次采样间的真实读写速率。</summary>
    public string DiskRates
    {
        get => GetProperty(() => DiskRates) ?? "—";
        private set => SetProperty(() => DiskRates, value);
    }

    /// <summary>只作用于本次确认的未挂载分区，重新选择即复位。</summary>
    public bool WritableMount
    {
        get => GetProperty(() => WritableMount);
        set => SetProperty(() => WritableMount, value);
    }

    /// <summary>打开磁盘详情或进入已挂载目录。</summary>
    public IAsyncRelayCommand<DiskNode> SelectDiskCommand { get; }

    /// <summary>切换详情、刷新清单和触发临时挂载确认。</summary>
    public IAsyncRelayCommand<string> DiskCommand { get; }

    /// <summary>启动新的只读采集，取消旧请求并限制同一服务器的并发连接数。</summary>
    void RefreshDisks()
    {
        if (!visible || !MatchesServer || !target.SshVerified)
            return;
        UiCancellation.Request(diskRead);
        diskLoading = true;
        OnPropertyChanged(nameof(DiskStatus));
        var source = new UiCancellation();
        diskRead = source;
        _ = WatchDisksAsync(source);
    }

    /// <summary>同时核对令牌、工作区和 SSH 核验状态，旧通道完成或取消时不能写入新页面。</summary>
    /// <param name="source">启动本次读取的取消源。</param>
    /// <returns>仅当前可见页面的最新请求可更新绑定。</returns>
    bool ReadingDisks(UiCancellation source) => visible && MatchesServer && diskRead == source &&
        !source.IsCancellationRequested && target.SshVerified;

    /// <summary>仅对只读磁盘查询的临时通信故障重连。认证、主机指纹及格式错误均直接报告。</summary>
    /// <param name="error">本次采集抛出的异常。</param>
    /// <returns>是否适合换一个 SSH 会话再读一次。</returns>
    internal static bool RetryDiskRead(Exception error) => error is TimeoutException or SshOperationTimeoutException
        or SshConnectionException { DisconnectReason: DisconnectReason.ConnectionLost }
        or SocketException { SocketErrorCode: SocketError.ConnectionReset or SocketError.ConnectionAborted or SocketError.TimedOut };

    /// <summary>限制重连次数并在释放旧 SSH 连接后重试，切页或主动刷新可中断等待。</summary>
    /// <param name="source">当前页面独有的取消源。</param>
    /// <returns>离开页面或采集失败后的回收任务。</returns>
    async Task WatchDisksAsync(UiCancellation source)
    {
        var token = source.Token;
        try
        {
            await diskSlot.WaitAsync(token);
            try
            {
                if (!ReadingDisks(source))
                    return;
                if (preview)
                {
                    SetDiskRows(DiskDemo.Create());
                    return;
                }
                // 同一次故障只重连一次。恢复并稳定采集一个清单周期后才允许下一次重连。
                long retryAfter = 0;
                while (ReadingDisks(source))
                {
                    try
                    {
                        await ReadDiskSessionAsync(source);
                        return;
                    }
                    catch (Exception error) when (ReadingDisks(source) && RetryDiskRead(error) &&
                        (retryAfter == 0 || !diskFailed && Environment.TickCount64 >= retryAfter))
                    {
                        retryAfter = Environment.TickCount64 + 60000;
                        ReportDiskFailure(error, true);
                        await Task.Delay(1000, token);
                    }
                }
            }
            finally { diskSlot.Release(); }
        }
        catch (Exception ex)
        {
            if (ReadingDisks(source))
                ReportDiskFailure(ex, false);
        }
        finally
        {
            if (diskRead == source)
                diskRead = null;
            await source.DisposeAsync();
        }
    }

    /// <summary>在独立 SSH 通道中刷新清单，在详情可见期间轮询速率。新会话使用新的计数基线。</summary>
    /// <param name="source">本页采集的取消源。</param>
    /// <returns>会话结束并释放后完成的只读任务。</returns>
    async Task ReadDiskSessionAsync(UiCancellation source)
    {
        target.RequireVerifiedConnection();
        await using var remote = new Remote(target);
        var token = source.Token;
        Dictionary<string, DiskCounters>? previous = null;
        long nextInventory = 0;
        bool sampleFailed = false;
        while (ReadingDisks(source))
        {
            if (Environment.TickCount64 >= nextInventory)
            {
                var devices = await DiskInventory.ReadAsync(remote, token);
                if (!ReadingDisks(source))
                    return;
                SetDiskRows(devices);
                nextInventory = Environment.TickCount64 + 60000;
            }
            if (Detail != null)
            {
                try
                {
                    var counters = await DiskInventory.SampleAsync(remote, token);
                    if (!ReadingDisks(source))
                        return;
                    if (Detail is { Drive.Name: var name } && counters.TryGetValue(name, out var counter))
                    {
                        var (readRate, writeRate) = counter.RateSince(previous?.GetValueOrDefault(name));
                        DiskRates = readRate is { } readBytes && writeRate is { } writeBytes
                            ? $"↓ {SizeText((long)readBytes)}/s   ↑ {SizeText((long)writeBytes)}/s" : "—";
                    }
                    else
                        DiskRates = "—";
                    previous = counters;
                    sampleFailed = false;
                }
                catch (Exception ex) when (ReadingDisks(source) && remote.IsConnected && !RetryDiskRead(ex))
                {
                    previous = null;
                    DiskRates = "—";
                    if (!sampleFailed)
                        log(target, Translate("未获取磁盘速率 · ", "Disk rates unavailable · ") + ex.Message);
                    sampleFailed = true;
                }
            }
            else
                previous = null;
            await Task.Delay(2000, token);
        }
    }

    /// <summary>将读盘异常压缩为可读提示，避免输出超时命令中包含的整段脚本。</summary>
    /// <param name="error">当前磁盘采集错误。</param>
    /// <param name="retrying">是否即将换一个只读会话自动重试。</param>
    internal void ReportDiskFailure(Exception error, bool retrying)
    {
        MarkDiskStale(retrying);
        var reason = error is TimeoutException or SshOperationTimeoutException
            ? Translate("磁盘读取超时", "Disk read timed out") : error.Message;
        log(target, reason + " · " + DiskStatus);
    }

    /// <summary>保留上次成功结果供查看，撤销过期挂载授权，避免把旧用量标成当前目标的容量。</summary>
    /// <param name="retrying">是否正在自动重试。</param>
    internal void MarkDiskStale(bool retrying)
    {
        diskLoading = retrying;
        diskFailed = true;
        detailVersion++;
        WritableMount = false;
        DiskRates = "—";
        OnPropertyChanged(nameof(DiskCurrent));
        OnPropertyChanged(nameof(DiskStale));
        OnPropertyChanged(nameof(DiskStatus));
        OnPropertyChanged(nameof(FreeText));
        OnPropertyChanged(nameof(TargetDisk));
    }

    /// <summary>替换设备快照，按真实设备和挂载点重新匹配选中项。异常只在首次出现时写入日志。</summary>
    /// <param name="drives">已完成解析的硬件快照。</param>
    void SetDiskRows(DiskDrive[] drives)
    {
        var rows = new List<DiskNode>();
        var warnings = new HashSet<string>();
        foreach (var drive in drives)
        {
            var header = new DiskNode(drive);
            rows.Add(header);
            if (header.HasWarning)
                warnings.Add(drive.Path + " · " + header.Warning);
            foreach (var volume in drive.Volumes)
            {
                var node = new DiskNode(drive, volume);
                rows.Add(node);
                if (node.HasWarning && !header.HasWarning)
                    warnings.Add(volume.Path + " · " + node.Warning);
            }
        }
        foreach (var issue in warnings.Except(diskWarnings))
            log(target, Translate("磁盘告警 · ", "Disk warning · ") + issue);
        diskWarnings = warnings;
        DiskRows = rows.ToArray();
        listingNewer = false;
        if (diskFailed && !preview)
            log(target, Translate("已重新读取磁盘清单", "Disk inventory refreshed"));
        diskLoading = diskFailed = false;
        if (Detail is { } selected)
            Detail = DiskRows.FirstOrDefault(selected.SameDevice);
        OnPropertyChanged(nameof(DiskRows));
        OnPropertyChanged(nameof(DiskCurrent));
        OnPropertyChanged(nameof(DiskStale));
        OnPropertyChanged(nameof(DiskStatus));
        SyncDiskSelection();
    }

    /// <summary>按当前目录定位磁盘。浏览和查看详情都不能重定向已提交的上传任务。</summary>
    void SyncDiskSelection()
    {
        var node = DiskNode.Resolve(DiskRows, CurrentPath);
        if (activeDisk != node)
        {
            if (activeDisk != null)
                activeDisk.Active = false;
            activeDisk = node;
            if (node != null)
                node.Active = true;
        }
        OnPropertyChanged(nameof(FreeText));
        OnPropertyChanged(nameof(TargetDisk));
    }

    /// <summary>检查选择是否仍属于当前服务器的当前快照。</summary>
    /// <param name="node">用户选中的行。</param>
    /// <returns>确认提示返回后重新检查该条件。</returns>
    bool IsCurrentDisk(DiskNode node) => visible && MatchesServer && target.SshVerified && DiskCurrent && DiskRows.Contains(node);

    /// <summary>只打开详情，不改变目录或文件选择。</summary>
    /// <param name="node">右击或键盘选中的物理盘或卷。</param>
    public void InspectDisk(DiskNode node)
    {
        if (!IsCurrentDisk(node))
            return;
        Detail = node;
        if (preview)
            DiskRates = "↓ 43 MiB/s   ↑ 14 MiB/s";
    }

    /// <summary>已挂载的卷通过原目录导航进入，其他设备仅打开详情。</summary>
    /// <param name="node">左侧磁盘行。</param>
    /// <returns>导航完成的任务。</returns>
    async Task SelectDiskAsync(DiskNode? node)
    {
        if (node == null || !IsCurrentDisk(node))
            return;
        if (!node.Mounted)
            InspectDisk(node);
        else
        {
            var before = detailVersion;
            await BrowseAsync(node.Label);
            if (before == detailVersion && ShowDetail && CurrentPath == node.Label &&
                activeDisk != null && node.SameDevice(activeDisk))
                InspectDisk(activeDisk);
        }
    }

    /// <summary>处理详情按钮和不依赖目录编辑的磁盘刷新。</summary>
    /// <param name="action">动作标识。</param>
    /// <returns>本次操作的异步任务。</returns>
    async Task DiskActionAsync(string? action)
    {
        if (!visible || !MatchesServer)
            return;
        switch (action)
        {
            case "details":
                if (ShowDetail)
                    Detail = null;
                else if ((activeDisk ?? DiskRows.FirstOrDefault()) is { } row)
                    InspectDisk(row);
                else
                    await BrowseAsync("disks");
                break;
            case "refresh":
                RefreshDisks();
                break;
            case "mount":
                await ConfirmMountAsync();
                break;
        }
    }

    /// <summary>挂载仅由用户发起并二次核对主机、卷、路径和读写模式。成功后重新采集，不伪造挂载状态。</summary>
    /// <returns>等待服务器互斥任务及新的目录读取。</returns>
    async Task ConfirmMountAsync()
    {
        if (Detail is not { Mountable: true, Volume: { } volume } node || !IsCurrentDisk(node) || !Ready)
            return;
        if (preview)
        {
            Message = Translate("离线演示不会挂载磁盘。", "Offline preview does not mount disks.");
            return;
        }
        var host = target;
        int inspected = detailVersion;
        bool writable = WritableMount && !volume.ReadOnly;
        string mode = writable ? Translate("读写（允许修改数据）", "Read/write (allows data changes)") :
            Translate("只读（不回放文件系统日志）", "Read only (no journal replay)");
        try
        {
            var prompt = $"{host.User}@{host.Host}:{host.Port}\n{node.Model} · {node.FileSystem} · {SizeText(volume.Size)}\n" +
                $"UUID  {volume.Uuid}\n{VolumeMount.MountPoint(volume)}\n{mode}\n\n" +
                Translate("仅挂载可信的数据分区。将使用 sudo 临时挂载，重启后失效。不格式化、不更改文件权限，禁止直接执行盘上程序。",
                    "Only mount trusted data. Uses sudo until reboot, without formatting or permission changes. Direct execution is disabled.");
            if (!await desktop.ConfirmAsync(Translate("确认临时挂载", "Confirm temporary mount"), prompt) ||
                !visible || !ReferenceEquals(target, host))
                return;
            if (!Ready || inspected != detailVersion || Detail is not { } current || !IsCurrentDisk(current) || !node.SameDevice(current) ||
                writable != (WritableMount && !volume.ReadOnly))
            {
                Message = Translate("磁盘或操作状态已变化，请重新核对。", "Disk or operation changed. Review it again.");
                return;
            }
            host.RequireVerifiedConnection();
            changing = true;
            UpdateActions();
            var path = "";
            bool success;
            try
            {
                success = await operate(host, "管理文件", async token =>
                {
                    path = await VolumeMount.MountAsync(host, volume, writable, token);
                    return Translate("已临时挂载到 ", "Mounted until reboot at ") + path;
                }, CancellationToken.None);
            }
            finally
            {
                changing = false;
                WritableMount = false;
                UpdateActions();
                if (visible && target == host)
                    RefreshDisks();
            }
            if (success && visible && ReferenceEquals(target, host) && path.Length > 0 && node.SameDevice(Detail))
            {
                Detail = null;
                await BrowseAsync(path);
            }
        }
        catch (Exception ex)
        {
            if (visible && target == host)
                Report(ex.Message);
        }
    }
}
