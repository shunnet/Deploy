namespace Snet.Deploy;

/// <summary>服务器详情的一次性系统快照，与持续监控的采样历史相互独立。</summary>
internal sealed partial class MainWindowModel
{
    CancellationTokenSource? snapshotSource;
    Target? snapshotTarget;
    IAsyncRelayCommand? refreshSnapshotCommand;

    /// <summary>手动刷新只读取一次，不启动轮询。</summary>
    public IAsyncRelayCommand RefreshSnapshotCommand => refreshSnapshotCommand ??= new AsyncRelayCommand(RefreshSnapshotAsync);

    /// <summary>服务器信息的采集时间，使用本机时间。</summary>
    public string SnapshotTime => snapshotSource != null ? Translate("正在读取…", "Reading…")
        : Current?.Snapshot is { } snapshot ? snapshot.Reading.At.ToString("yyyy-MM-dd HH:mm:ss")
        : Translate("读取失败，请刷新", "Unavailable. Refresh to retry.");

    /// <summary>主机、发行版及开机时长。</summary>
    public string SnapshotSystem => Current?.Snapshot is { } s
        ? $"{s.Host}  ·  {s.SystemName}" + (s.Uptime is { } duration
            ? Translate($"  ·  已运行 {duration.Days} 天 {duration.Hours} 小时", $"  ·  Uptime {duration.Days}d {duration.Hours}h") : "")
        : "—";

    /// <summary>优先使用本次快照的实际架构，尚无快照时使用运行时探测结果。</summary>
    public string Architecture => Current?.Snapshot?.Architecture switch
    {
        "aarch64" or "arm64" => "arm64",
        "x86_64" or "amd64" => "x64",
        _ => Current?.Arch ?? ""
    };

    /// <summary>系统内核与处理器架构。</summary>
    public string SnapshotKernel => Current?.Snapshot is { } s ? $"{s.Kernel}  ·  {s.Architecture}" : "—";

    /// <summary>CPU 型号、可用核心数与当前使用率。</summary>
    public string SnapshotCpu => Current?.Snapshot is { } s
        ? $"{s.Processor}" + (s.Cores is int cores ? Translate($"  ·  {cores} 核", $"  ·  {cores} cores") : "")
        + (s.Threads is int threads ? Translate($"  ·  {threads} 线程", $"  ·  {threads} threads") : "")
        + $"  ·  {s.Reading.Cpu:F1}%" : "—";

    /// <summary>内存使用估算值、总量及占用率。</summary>
    public string SnapshotMemory => Current?.Snapshot?.Reading is { } sample
        ? $"{sample.Ram * sample.Total / 100:F1} / {sample.Total:F1} GiB  ·  {sample.Ram:F1}%" : "—";

    /// <summary>根分区已用空间与总容量。</summary>
    public string SnapshotDisk => Current?.Snapshot?.Reading.Disk ?? "—";

    /// <summary>逐卡显示型号、负载、显存和温度，缺失的字段不显示为零。</summary>
    public string SnapshotGpu
    {
        get
        {
            if (Current?.Snapshot?.Reading is not { } sample)
                return "—";
            var lines = new List<string>();
            foreach (var card in sample.Gpus)
            {
                string load = card.Load is double percent ? $"{percent:F1}%" : "—";
                string used = double.IsFinite(card.Used) ? $"{card.Used:F1}" : "—";
                string total = card.Total > 0 ? $"{card.Total:F1}" : "—";
                lines.Add($"{card.Name}  ·  {load}  ·  {Translate("显存", "VRAM")} {used} / {total} GiB" +
                    (card.Temp.Length > 0 ? $"  ·  {card.Temp} °C" : ""));
            }
            var issue = GpuStatus(sample, sample.Gpus.Count, false);
            if (issue.Length > 0)
                lines.Add(issue);
            return string.Join(Environment.NewLine, lines);
        }
    }

    /// <summary>选中服务器变化或读取结束后刷新静态快照。</summary>
    void NotifySnapshot()
    {
        OnPropertyChanged(nameof(Architecture));
        OnPropertyChanged(nameof(SnapshotTime));
        OnPropertyChanged(nameof(SnapshotSystem));
        OnPropertyChanged(nameof(SnapshotKernel));
        OnPropertyChanged(nameof(SnapshotCpu));
        OnPropertyChanged(nameof(SnapshotMemory));
        OnPropertyChanged(nameof(SnapshotDisk));
        OnPropertyChanged(nameof(SnapshotGpu));
    }

    /// <summary>切换页面或重新连接时取消正在进行的独立快照请求。</summary>
    /// <param name="target">仅取消此目标的请求，留空则取消当前快照。</param>
    void CancelSnapshot(Target? target = null)
    {
        if (target != null && !ReferenceEquals(target, snapshotTarget))
            return;
        var previous = snapshotSource;
        snapshotSource = null;
        snapshotTarget = null;
        previous?.Cancel();
    }

    /// <summary>复用测试连接的 SSH 会话，一条命令读取系统字段与单次监控数据。</summary>
    /// <param name="target">接收本次系统快照的主机。</param>
    /// <param name="remote">已核验的 SSH 会话。</param>
    /// <param name="token">取消快照的令牌。</param>
    /// <returns>读取并解析快照的任务。</returns>
    async Task ReadSnapshotAsync(Target target, Remote remote, CancellationToken token)
    {
        try
        {
            var command = Remote.Script("snapshot") + " && " + Remote.Script("monitor", "export LC_ALL=C\n");
            var result = await remote.RunAsync(command, token);
            token.ThrowIfCancellationRequested();
            target.Snapshot = HostSnapshot.Parse(result);
        }
        catch (Exception error) when (!token.IsCancellationRequested && remote.IsConnected)
        {
            target.Snapshot = null;
            Log(target.Name + Translate(" · 读取系统快照失败 · ", " · Snapshot failed · ") + error.Message, "Warn", target: target);
        }
    }

    /// <summary>首次打开已部署主机或点击刷新时创建短连接，切换目标后忽略旧结果。</summary>
    /// <returns>更新所选主机快照的任务。</returns>
    async Task RefreshSnapshotAsync()
    {
        if (!InfoVisible || Current is not { } target || snapshotSource != null || closing)
            return;
        if (preview)
        {
            if (target.Snapshot is { } demo)
                target.Snapshot = demo with { Reading = demo.Reading with { At = DateTime.Now } };
            NotifySnapshot();
            return;
        }
        using var source = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        snapshotSource = source;
        snapshotTarget = target;
        NotifySnapshot();
        try
        {
            using var remote = new Remote(target);
            await ReadSnapshotAsync(target, remote, source.Token);
        }
        catch (Exception) when (source.IsCancellationRequested) { }
        catch (Exception error)
        {
            target.SshVerified = false;
            target.Snapshot = null;
            if (target.State == "已连接")
                target.State = "离线";
            UpdateRow(target);
            Log($"{target.Name} · SSH · {error.Message}", "Error", target: target);
        }
        finally
        {
            if (snapshotSource == source)
            {
                snapshotSource = null;
                snapshotTarget = null;
                if (!closing)
                    NotifyDetails();
            }
        }
    }
}
