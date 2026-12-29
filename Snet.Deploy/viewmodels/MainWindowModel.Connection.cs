namespace Snet.Deploy;

/// <summary>按服务器会话维护连接状态，独立于当前页签、搜索结果和正在查看的部署包。</summary>
internal sealed partial class MainWindowModel
{
    readonly Dictionary<Guid, (Guid Id, Target Server, UiCancellation Source)> heartbeats = [];
    LocalNetworkMonitor? localNetwork;

    /// <summary>配置替换后仅继承相同 SSH 身份的心跳，删除、复制或更换凭据不能沿用旧结果。</summary>
    void SyncConnections()
    {
        if (preview || closing)
            return;
        var live = items.ToDictionary(server => server.SessionId);
        foreach (var (session, watch) in heartbeats.ToArray())
        {
            if (!live.TryGetValue(session, out var next))
                StopHeartbeat(watch.Server);
            else if (!ReferenceEquals(next, watch.Server))
            {
                var previous = watch.Server;
                if (HasConnection(next) && previous.SameHost(next) && previous.User == next.User &&
                    previous.Key == next.Key && previous.Secret == next.Secret && previous.Pin == next.Pin)
                    heartbeats[session] = (watch.Id, next, watch.Source);
                else
                    StopHeartbeat(previous);
            }
        }
        foreach (var server in items)
            if (HasConnection(server) && server.State != "设置网络")
                StartHeartbeat(server);
    }

    /// <summary>只在当前会话已完成 SSH 认证后开始检测，包括随后可能长时间运行的安装和构建。</summary>
    /// <param name="target">已成功认证的工作区目标，不能是部署包的临时副本。</param>
    void StartHeartbeat(Target target)
    {
        if (preview || closing || readOnly || !target.Approved || target.Pin.Length == 0 ||
            target.State == "离线" || heartbeats.ContainsKey(target.SessionId))
            return;
        var source = new UiCancellation(lifetime.Token);
        var id = Guid.NewGuid();
        heartbeats.Add(target.SessionId, (id, target, source));
        localNetwork ??= new LocalNetworkMonitor(LinkLost);
        localNetwork.Track(id, target.Host);
        // 认证已完成，但安装及快照读取期间仍保持主界面的“连接中”状态。
        _ = WatchConnectionAsync(target with { SshVerified = true }, source);
    }

    /// <summary>先使本次检测失效，再异步关闭通道，防止旧连接回调覆盖重连结果。</summary>
    /// <param name="target">结束检测的服务器。</param>
    void StopHeartbeat(Target target)
    {
        if (!heartbeats.Remove(target.SessionId, out var watch))
            return;
        localNetwork?.Remove(watch.Id);
        UiCancellation.Request(watch.Source);
        if (heartbeats.Count == 0)
        {
            localNetwork?.Dispose();
            localNetwork = null;
        }
    }

    /// <summary>本机网卡明确掉线时立即处理该网卡上仍有效的会话。</summary>
    /// <param name="id">本次网络路径监听的唯一标识。</param>
    void LinkLost(Guid id)
    {
        var target = heartbeats.Values.FirstOrDefault(watch => watch.Id == id).Server;
        if (target != null)
            MarkDisconnected(target, Translate("本机网络连接已断开", "Local network link down"));
    }

    /// <summary>心跳仅在确认失联时返回界面线程。正常探测不更新绑定，也不产生运行日志。</summary>
    /// <param name="snapshot">本次认证的连接快照。</param>
    /// <param name="source">只属于本次检测的取消源。</param>
    /// <returns>监测结束且取消源已释放的任务。</returns>
    async Task WatchConnectionAsync(Target snapshot, UiCancellation source)
    {
        try
        {
            await SshHeartbeat.WatchAsync(snapshot, source.Token);
        }
        catch (Exception) when (source.IsCancellationRequested || closing) { }
        catch (Exception error)
        {
            if (heartbeats.TryGetValue(snapshot.SessionId, out var watch) && watch.Source == source)
                MarkDisconnected(watch.Server, Translate("SSH 心跳检测失败", "SSH heartbeat failed") + " · " + error.GetType().Name);
        }
        finally
        {
            await source.DisposeAsync();
        }
    }

    /// <summary>清除仅对本次在线会话有效的缓存，写盘期间生成的服务器副本也遵循相同规则。</summary>
    /// <param name="target">需要重置的服务器。</param>
    static void ClearConnection(Target target)
    {
        target.SshVerified = false;
        target.State = "离线";
        target.Snapshot = null;
        target.History.Clear();
        target.Report = "尚未检查";
    }

    /// <summary>辅助页面单独登录失败时，避免中止仍有独立心跳的部署或传输。全机失联由心跳或网卡事件确认。</summary>
    /// <param name="target">读取失败的页签所属目标。</param>
    /// <returns>只应更新当前页面的错误，不应取消同机其他操作时返回真。</returns>
    bool IsolatedReadFailure(Target target) => target.State == "设置网络" ||
        IsBusy(target) && heartbeats.ContainsKey(target.SessionId);

    /// <summary>已打开的功能检测到 SSH 通道中断，统一清除该目标的旧状态。</summary>
    /// <param name="target">报告断线的工作区服务器。</param>
    internal void MarkDisconnected(Target target) => MarkDisconnected(target, Translate("SSH 连接已断开", "SSH disconnected"));

    /// <summary>只结束失联主机的任务。保留可信指纹、部署结果与文件断点，不自动重放任何写入。</summary>
    /// <param name="target">发生断线的服务器。</param>
    /// <param name="reason">不含凭据的本地化诊断。</param>
    void MarkDisconnected(Target target, string reason)
    {
        if (closing || target.State is "离线" or "设置网络" || !items.Any(item => ReferenceEquals(item, target)) ||
            !target.SshVerified && !heartbeats.ContainsKey(target.SessionId))
            return;
        StopHeartbeat(target);
        ClearConnection(target);
        installationStages.Remove(target.SessionId);
        CancelSnapshot(target);
        DisconnectFiles(target);
        Stop(target);
        if (watching.Remove(target))
            UpdateWatching();
        if (target.LastDeployment == DeploymentOutcome.Running)
        {
            target.LastDeployment = DeploymentOutcome.Failed;
            target.LastDeploymentError = Translate("连接中断，重试前请核实远端部署状态。", "Connection lost. Verify the remote deployment before retrying.");
            Advance(target, target.Stage, true);
        }
        UpdateRow(target);
        if (ReferenceEquals(Current, target))
        {
            CancelVersionRead();
            MonitorPaused = false;
            ResetMonitor("");
            NotifyDetails();
        }
        Log(target.Name + " · " + reason + Translate("。请检查网络后重新测试连接。", ". Check the network and reconnect."), "Warn", target);
    }
}
