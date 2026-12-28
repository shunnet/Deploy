namespace Snet.Deploy;

/// <summary>磁盘清单和只在详情展开期间采集的物理设备速率。与目录、上传通道独立。</summary>
internal sealed partial class FileBrowserViewModel
{
    readonly SemaphoreSlim diskSlot = new(1, 1);
    UiCancellation? diskRead;
    HashSet<string> diskWarnings = [];
    DiskNode? activeDisk;
    bool listingNewer;
    int detailVersion;

    /// <summary>按物理盘及卷顺序平铺的虚拟化列表。</summary>
    public DiskNode[] DiskRows { get; private set; } = [];

    /// <summary>显示磁盘导航，切换时不改变当前目录。</summary>
    public bool ShowDisks => Group == "disks";

    /// <summary>上传时显示已锁定的目标分区，空闲时跟随选中目录。</summary>
    public DiskNode? TargetDisk => DiskNode.Resolve(DiskRows, TargetPath);

    /// <summary>读取进度、空清单或读取失败原因。</summary>
    public string DiskStatus
    {
        get => GetProperty(() => DiskStatus) ?? "";
        private set => SetProperty(() => DiskStatus, value);
    }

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
        if (DiskRows.Length == 0)
            DiskStatus = Translate("正在读取磁盘…", "Loading disks…");
        var source = new UiCancellation();
        diskRead = source;
        _ = WatchDisksAsync(source);
    }

    /// <summary>可见期间复用一个独立 SSH 通道。清单低频更新，详情仅轮询轻量计数。</summary>
    /// <param name="source">当前页面独有的取消源。</param>
    /// <returns>离开页面或采集失败后的回收任务。</returns>
    async Task WatchDisksAsync(UiCancellation source)
    {
        var token = source.Token;
        bool Current() => visible && MatchesServer && diskRead == source && !token.IsCancellationRequested && target.SshVerified;
        try
        {
            await diskSlot.WaitAsync(token);
            try
            {
                if (!Current())
                    return;
                if (preview)
                {
                    SetDiskRows(DiskDemo.Create());
                    return;
                }
                target.RequireVerifiedConnection();
                await using var remote = new Remote(target);
                Dictionary<string, DiskCounters>? previous = null;
                long nextInventory = 0;
                bool sampleFailed = false;
                while (Current())
                {
                    if (Environment.TickCount64 >= nextInventory)
                    {
                        var devices = await DiskInventory.ReadAsync(remote, token);
                        if (!Current())
                            return;
                        SetDiskRows(devices);
                        nextInventory = Environment.TickCount64 + 60000;
                    }
                    if (Detail != null)
                    {
                        try
                        {
                            var counters = await DiskInventory.SampleAsync(remote, token);
                            if (!Current())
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
                        catch (Exception ex) when (Current() && remote.IsConnected)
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
            finally { diskSlot.Release(); }
        }
        catch (Exception ex)
        {
            if (Current())
            {
                SetDiskRows([]);
                DiskStatus = Translate("磁盘信息不可用，请刷新重试", "Disk information unavailable. Refresh to retry.");
                log(target, DiskStatus + " · " + ex.Message);
            }
        }
        finally
        {
            if (diskRead == source)
                diskRead = null;
            await source.DisposeAsync();
        }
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
        DiskStatus = rows.Count == 0 ? Translate("未发现磁盘", "No disks found") : "";
        if (Detail is { } selected)
            Detail = DiskRows.FirstOrDefault(selected.SameDevice);
        OnPropertyChanged(nameof(DiskRows));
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
    bool IsCurrentDisk(DiskNode node) => visible && MatchesServer && target.SshVerified && DiskRows.Contains(node);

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
            if (!Ready || Detail is not { } current || !IsCurrentDisk(current) || !node.SameDevice(current) ||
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
