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

    /// <summary>独立心跳失败时只采信同一会话正在上传的远端写入确认，过期后重新核实 SSH。</summary>
    /// <param name="session">当前受监视的服务器会话。</param>
    /// <returns>该会话是否仍有近期的有效写入应答。</returns>
    bool ReceivingUploadReplies(Guid session) => deploymentUploads.TryGetValue(session, out var upload) &&
        upload.HasRecentResponse(TimeSpan.FromSeconds(5));

    /// <summary>心跳异常时回到界面线程复核。上传仍在收到远端应答时不取消任务，也不反复登录。</summary>
    /// <param name="snapshot">本次认证的连接快照。</param>
    /// <param name="source">只属于本次检测的取消源。</param>
    /// <returns>监测结束且取消源已释放的任务。</returns>
    async Task WatchConnectionAsync(Target snapshot, UiCancellation source)
    {
        var delay = new Progress<bool>(slow =>
        {
            if (closing || source.IsCancellationRequested ||
                !heartbeats.TryGetValue(snapshot.SessionId, out var current) || current.Source != source)
                return;
            Log(current.Server.Name + (slow
                ? Translate(" · SSH 回应较慢，正在等待原通道恢复。", " · Slow SSH reply. Waiting on the existing channel.")
                : Translate(" · SSH 心跳已恢复。", " · SSH heartbeat recovered.")), slow ? "Warn" : "SSH", current.Server);
        });
        try
        {
            while (true)
            {
                try
                {
                    await SshHeartbeat.WatchAsync(snapshot, source.Token, delay);
                    return;
                }
                catch (Exception error) when (SshHeartbeat.IsTransient(error))
                {
                    if (closing || source.IsCancellationRequested ||
                        !heartbeats.TryGetValue(snapshot.SessionId, out var watch) || watch.Source != source)
                        return;
                    if (!ReceivingUploadReplies(snapshot.SessionId))
                        throw;
                    Log(watch.Server.Name + Translate(" · SSH 心跳异常，近期收到 SFTP 写入确认，部署继续，稍后复核连接。",
                        " · SSH heartbeat interrupted. Recent SFTP writes were acknowledged. Deployment will continue while SSH is rechecked."), "Warn", watch.Server);
                    do
                    {
                        await Task.Delay(1000, source.Token);
                    }
                    while (ReceivingUploadReplies(snapshot.SessionId));
                }
            }
        }
        catch (Exception) when (source.IsCancellationRequested || closing) { }
        catch (Exception error)
        {
            if (heartbeats.TryGetValue(snapshot.SessionId, out var watch) && watch.Source == source)
                MarkDisconnected(watch.Server, error is TimeoutException
                    ? Translate("SSH 心跳重试后仍未收到应答", "No SSH heartbeat response after retry")
                    : Translate("SSH 心跳检测失败", "SSH heartbeat failed") + " · " + error.GetType().Name);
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

    /// <summary>辅助页面使用独立通道。单页读取失败不代表整台主机离线，由当前会话的心跳或网卡事件确认。</summary>
    /// <param name="target">读取失败的页签所属目标。</param>
    /// <returns>只应更新当前页面的错误，不应取消同机其他操作时返回真。</returns>
    bool IsolatedReadFailure(Target target) => target.State == "设置网络" ||
        heartbeats.TryGetValue(target.SessionId, out var watch) && ReferenceEquals(watch.Server, target);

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
        QueueTrayNotice(target, TrayNoticeKind.Disconnect);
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
            QueueTrayNotice(target, TrayNoticeKind.DeploymentFailure);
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
