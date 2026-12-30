namespace Snet.Deploy;

/// <summary>仅为当前可见的目标复用一个采样连接。</summary>
internal sealed partial class MainWindowModel
{
    UiCancellation? monitoring;
    IRelayCommand? toggleMonitorCommand;

    /// <summary>暂停只停止采样，保留当前页和最后一帧。</summary>
    public bool MonitorPaused
    {
        get => GetProperty(() => MonitorPaused);
        private set
        {
            if (SetProperty(() => MonitorPaused, value))
                OnPropertyChanged(nameof(MonitorAction));
        }
    }

    /// <summary>可用时才显示采样开关。</summary>
    public bool CanMonitor => MonitorVisible && HasConnection(Current);

    /// <summary>监控按钮的下一步操作。</summary>
    public string MonitorAction => MonitorPaused ? Translate("继续采样", "Resume monitoring") : Translate("暂停采样", "Pause monitoring");

    /// <summary>暂停时取消采样通道，继续时创建新的会话。</summary>
    public IRelayCommand ToggleMonitorCommand => toggleMonitorCommand ??= new RelayCommand(() =>
    {
        if (!CanMonitor || Current is not { } target)
            return;
        MonitorPaused = !MonitorPaused;
        if (!MonitorPaused)
        {
            _ = RunGuardedAsync(() => MonitorAsync(target));
            return;
        }
        var source = monitoring;
        monitoring = null;
        UiCancellation.Request(source);
        MonitorNote = Translate("已暂停采样", "Monitoring paused") +
            (target.History.LastOrDefault() is { } last ? $"  ·  {last.At:HH:mm:ss}" : "");
    });

    /// <summary>资源卡片列表，只有硬件信息变化时才重新生成。</summary>
    public IReadOnlyList<MetricViewModel> Metrics
    {
        get => GetProperty(() => Metrics) ?? [];
        private set => SetProperty(() => Metrics, value);
    }

    /// <summary>采样时间、磁盘容量或当前连接错误。</summary>
    public string MonitorNote
    {
        get => GetProperty(() => MonitorNote) ?? "";
        private set => SetProperty(() => MonitorNote, value);
    }

    /// <summary>创建 CPU、内存、所有显卡及显存的有界曲线。</summary>
    /// <param name="sample">提供主机内存容量的最新采样。</param>
    /// <param name="devices">当前会话已发现的显卡集合。</param>
    void CreateMetrics(Sample sample, IEnumerable<Card> devices)
    {
        var list = new List<MetricViewModel>
        {
            new("CPU",s=>s.Cpu),
            new($"RAM  ·  {sample.Total:F1} GiB",s=>s.Ram)
        };
        foreach (var gpu in devices)
        {
            Card? Find(Sample frame) => frame.Gpus.FirstOrDefault(card => card.Identity == gpu.Identity);
            list.Add(new(gpu.Name, s => Find(s)?.Load, s => Find(s) is { Temp.Length: > 0 } card ? $"{card.Temp} °C" : ""));
            list.Add(new(gpu.Total > 0 ? $"VRAM  ·  {gpu.Total:F1} GiB" : "VRAM", s => Find(s) is { Total: > 0 } card && double.IsFinite(card.Used) ? 100 * card.Used / card.Total : null,
                s => Find(s) is { } card && double.IsFinite(card.Used) ? $"{card.Used:F1} GiB" : ""));
        }
        Metrics = list;
    }

    /// <summary>只缓存当前会话的显卡身份和容量，缺测时图表保留但数值留空。</summary>
    /// <param name="devices">按设备标识缓存的显卡。</param>
    /// <param name="frame">本次收到的采样。</param>
    /// <returns>设备信息发生变化时返回真。</returns>
    static bool MergeDevices(Dictionary<string, Card> devices, Sample frame)
    {
        bool changed = false;
        foreach (var card in frame.Gpus)
        {
            if (devices.TryGetValue(card.Identity, out var known) && known.Name == card.Name && (!(card.Total > 0) || known.Total.Equals(card.Total)))
                continue;
            devices[card.Identity] = card;
            changed = true;
        }
        return changed;
    }

    /// <summary>区分工具缺失、查询超时、部分字段不可用和驱动错误。</summary>
    /// <param name="frame">当前资源采样。</param>
    /// <param name="count">历史已知设备数。</param>
    /// <param name="live">当前是否仍在连续采集。</param>
    /// <returns>显卡异常提示，读数完整时为空。</returns>
    static string GpuStatus(Sample frame, int count, bool live = true) => frame.GpuIssue switch
    {
        "missing" => Translate("未找到 nvidia-smi", "nvidia-smi not found"),
        "124" when !live => Translate("GPU 查询超时", "GPU query timed out"),
        "124" => Translate("GPU 查询超时，正在重试", "GPU timeout, retrying"),
        "partial" => Translate("部分 GPU 指标不可用", "Partial GPU readings"),
        "invalid" => Translate("GPU 输出格式异常", "Invalid GPU output"),
        "empty" => Translate("未检测到 GPU", "No GPU detected"),
        "" when frame.Gpus.Count < count => Translate("部分显卡暂无读数", "Missing GPU readings"),
        "" when count == 0 => Translate("暂无 GPU 读数", "No GPU data"),
        "" => "",
        var code => Translate($"nvidia-smi 退出码 {code}", $"nvidia-smi exit {code}")
    };

    /// <summary>仅本次会话验证过且仍受信任的目标可显示详情或执行预检。</summary>
    /// <param name="target">当前选择的主机。</param>
    /// <returns>本次会话已核验且主机仍可信时返回真。</returns>
    bool HasConnection(Target? target) => target is { SshVerified: true } &&
        (preview || (!readOnly && target.Approved && target.Pin.Length > 0));

    /// <summary>依赖 SSH 的详情页共用的连接提示。</summary>
    public string ConnectionPrompt
    {
        get
        {
            if (Current is not { } target || Tab is not (0 or 1 or 2 or 3 or 4 or 5 or 6))
                return "";
            if (HasConnection(target))
                return MonitorVisible ? samplingError : "";
            if (installationStages.TryGetValue(target.SessionId, out var stage))
                return stage;
            if (!preview && (readOnly || !target.Approved))
                return readOnly ? Translate("配置只读，请先检查本地配置文件。", "Read-only configuration. Check the local configuration file.")
                    : Translate("请先编辑并保存服务器，确认导入配置。", "Review and save the imported server first.");
            if (target.State == "连接中")
                return Translate("正在连接 SSH…", "Connecting to SSH…");
            if (target.State == "离线")
                return Translate("SSH 连接已断开，请检查网络后重新连接。", "SSH disconnected. Check the network and reconnect.");
            if (target.State == "操作失败")
                return Translate("SSH 未连接，请查看运行日志并重试。", "SSH not connected. Check the log and retry.");
            return Tab switch
            {
                0 => Translate("SSH 未连接，测试连接成功后将显示服务器信息。", "Test the SSH connection to view server information."),
                3 => Translate("SSH 未连接，连接成功后将自动读取全部网卡和 IP 地址。", "Connect via SSH to load all network adapters and IP addresses automatically."),
                6 => Translate("SSH 未连接，连接成功后将自动读取远程目录。", "Connect via SSH to load the remote directory automatically."),
                5 => Translate("SSH 未连接，连接成功后可使用命令台。", "Connect via SSH to open the terminal."),
                4 => Translate("SSH 未连接，测试连接成功后将自动读取版本记录。", "Test the SSH connection to load the current and previous releases automatically."),
                2 => Translate("SSH 未连接，点击下方插头，连接成功后自动执行预检。", "Use the plug below to connect via SSH and run preflight checks."),
                _ => Translate("请先测试连接，连接成功后将自动开始资源监控。", "Test the connection to start monitoring automatically.")
            };
        }
    }

    string samplingError = "";

    /// <summary>安装依赖时 SSH 已握手，不再显示断开图标。</summary>
    public bool ShowingInstallation => Current is { } target && installationStages.ContainsKey(target.SessionId) && !HasConnection(target);

    /// <summary>只有已确认配置并且目标空闲时才允许发起连接测试。</summary>
    public bool CanTestConnection => ConnectionPrompt.Length > 0 && Current is { } target &&
        (preview || (!readOnly && target.Approved)) && target.State != "连接中" && !IsBusy(target);

    /// <summary>复用服务器行的测试连接命令，完成后由当前页签决定是否继续读取。</summary>
    public IAsyncRelayCommand ConnectDetailsCommand => connectDetailsCommand ??= new AsyncRelayCommand(() =>
        Current is { } target && CanTestConnection ? TestAsync(target) : Task.CompletedTask);

    IAsyncRelayCommand? connectDetailsCommand;

    /// <summary>同步连接提示及操作入口。</summary>
    void NotifyConnection()
    {
        OnPropertyChanged(nameof(ConnectionPrompt));
        OnPropertyChanged(nameof(ShowingInstallation));
        OnPropertyChanged(nameof(CanTestConnection));
        OnPropertyChanged(nameof(CanMonitor));
        visitPackageCommand?.NotifyCanExecuteChanged();
    }

    /// <summary>取消旧会话并清除画面，避免把旧数据误判为当前实时读数。</summary>
    /// <param name="note">监控栏提示。</param>
    /// <param name="prompt">连接区域的附加说明。</param>
    void ResetMonitor(string note, string prompt = "")
    {
        var previous = monitoring;
        monitoring = null;
        UiCancellation.Request(previous);
        Metrics = [];
        MonitorNote = note;
        samplingError = prompt;
        NotifyConnection();
    }

    /// <summary>仅在本次会话验证成功后连接采样通道，切换目标时取消旧任务。</summary>
    /// <param name="target">当前页需要持续采样的主机。</param>
    /// <returns>切换目标、暂停或退出时结束的采样任务。</returns>
    async Task MonitorAsync(Target target)
    {
        if (!HasConnection(target))
        {
            ResetMonitor(Translate("SSH 未连接", "SSH not connected"));
            return;
        }
        ResetMonitor(Translate("正在连接监控通道…", "Connecting to monitoring session…"));
        await using var source = new UiCancellation(lifetime.Token);
        monitoring = source;
        var remote = new Remote(target);
        bool connected = false;
        bool retrying = false;
        try
        {
            if (!preview)
                await remote.OpenShellAsync(source.Token);
            source.Token.ThrowIfCancellationRequested();
            connected = true;
            MonitorNote = Translate("SSH 已连接，正在采样…", "SSH connected. Sampling…");
            var script = Remote.Script("monitor", "export LC_ALL=C\n");
            var devices = new Dictionary<string, Card>(StringComparer.Ordinal);
            foreach (var past in target.History)
                MergeDevices(devices, past);
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(2));
            int hiddenTicks = 0;
            do
            {
                // 后台每五个周期采样一次，恢复后下一次两秒刻度立即恢复正常采样。
                if (InTray && ++hiddenTicks < 5)
                    continue;
                hiddenTicks = 0;
                if (!preview)
                {
                    Sample sample;
                    try
                    {
                        sample = Sample.Parse(await remote.RunAsync(script, source.Token));
                    }
                    catch (Exception error) when ((error is TimeoutException or Renci.SshNet.Common.SshOperationTimeoutException)
                        && !source.IsCancellationRequested && monitoring == source)
                    {
                        // 仅重试只读采样。保留最近一帧，连续两次超时后由用户决定是否继续。
                        MonitorNote = retrying
                            ? Translate("连续采样超时，已暂停。点击继续重试。", "Sampling timed out twice. Monitoring paused. Resume to retry.")
                            : Translate("采样超时，正在重新连接监控通道…", "Sampling timed out. Reconnecting the monitor…");
                        Log(target.Name + " · " + MonitorNote, "Warn", target);
                        if (retrying)
                        {
                            MonitorPaused = true;
                            return;
                        }
                        retrying = true;
                        var previous = remote;
                        remote = new Remote(target);
                        await previous.DisposeAsync();
                        await Task.Delay(1000, source.Token);
                        if (monitoring != source || !ReferenceEquals(Current, target) || !CanMonitor || MonitorPaused)
                            return;
                        continue;
                    }
                    source.Token.ThrowIfCancellationRequested();
                    retrying = false;
                    target.History.Add(sample);
                    if (target.History.Count > 90)
                        target.History.RemoveAt(0);
                }
                var frame = target.History[^1];
                if (MergeDevices(devices, frame) || Metrics.Count == 0)
                    CreateMetrics(frame, devices.Values);
                var status = GpuStatus(frame, devices.Count);
                foreach (var metric in Metrics)
                    metric.Update(target.History);
                MonitorNote = $"{frame.At:HH:mm:ss}  ·  {Translate("磁盘", "Disk")} {frame.Disk}" +
                    (status.Length > 0 ? "  ·  " + status : "");
                if (preview)
                    return;
            } while (await timer.WaitForNextTickAsync(source.Token));
        }
        catch (Exception) when (source.IsCancellationRequested) { }
        catch (Exception error) when (monitoring == source)
        {
            var state = !connected ? Translate("SSH 连接失败", "SSH connection failed")
                : !remote.IsConnected ? Translate("SSH 连接已断开", "SSH disconnected")
                : Translate("资源采样失败", "Sampling failed");
            if (!remote.IsConnected && !IsolatedReadFailure(target))
                MarkDisconnected(target);
            else
                ResetMonitor(state, Translate("请重新测试连接。", "Test the connection again."));
            Log($"{target.Name} · {state} · {error.Message}", "Error", target: target);
        }
        finally
        {
            if (monitoring == source)
                monitoring = null;
            await remote.DisposeAsync();
        }
    }
}
