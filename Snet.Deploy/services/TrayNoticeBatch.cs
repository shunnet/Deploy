namespace Snet.Deploy;

/// <summary>按服务器会话、事件类别合并短时间内的通知，仅读取显示名称，避免把日志和凭据送入系统通知。</summary>
internal sealed class TrayNoticeBatch
{
    static readonly TrayNoticeKind[] order = [TrayNoticeKind.DeploymentFailure, TrayNoticeKind.Disconnect,
        TrayNoticeKind.Reconnect, TrayNoticeKind.DeploymentSuccess, TrayNoticeKind.Transfer];
    readonly Dictionary<(Guid Session, TrayNoticeKind Kind), string> pending = [];

    /// <summary>检查通知总开关和分类开关。</summary>
    /// <param name="settings">当前托盘偏好。</param>
    /// <param name="kind">即将发出的事件类别。</param>
    /// <returns>本类事件是否允许发出。</returns>
    static bool Enabled(TrayPreferences settings, TrayNoticeKind kind) => settings.Notifications && kind switch
    {
        TrayNoticeKind.DeploymentSuccess => settings.NotifyDeploymentSuccess,
        TrayNoticeKind.DeploymentFailure => settings.NotifyDeploymentFailure,
        TrayNoticeKind.Transfer => settings.NotifyTransfer,
        TrayNoticeKind.Disconnect => settings.NotifyDisconnect,
        TrayNoticeKind.Reconnect => settings.NotifyReconnect,
        _ => false
    };

    /// <summary>同类结果去重，断线与恢复只保留窗口内的最后一次状态，关闭某类提示时也撤销过期状态。</summary>
    /// <param name="target">实际操作的目标。</param>
    /// <param name="kind">刚刚出现的事件。</param>
    /// <param name="settings">事件发生时的通知偏好。</param>
    /// <returns>是否需要等待合并后显示。</returns>
    internal bool Add(Target target, TrayNoticeKind kind, TrayPreferences settings)
    {
        if (kind is TrayNoticeKind.Disconnect or TrayNoticeKind.Reconnect)
            pending.Remove((target.SessionId, kind == TrayNoticeKind.Disconnect ? TrayNoticeKind.Reconnect : TrayNoticeKind.Disconnect));
        if (Enabled(settings, kind))
            pending[(target.SessionId, kind)] = target.Name;
        return pending.Count != 0;
    }

    /// <summary>合并为一条系统通知，含异常时优先展示异常类别，并在发送前再次检查设置。</summary>
    /// <param name="settings">显示时的托盘偏好。</param>
    /// <returns>当前批次的摘要，没有允许的通知时为空。</returns>
    internal TrayNotice? Take(TrayPreferences settings)
    {
        var messages = new List<string>();
        TrayNoticeKind? first = null;
        foreach (var kind in order)
        {
            if (!Enabled(settings, kind))
                continue;
            var names = pending.Where(item => item.Key.Kind == kind).Select(item => item.Value).ToArray();
            if (names.Length == 0)
                continue;
            first ??= kind;
            string subject = names.Length == 1 && pending.Count == 1
                ? string.Concat(names[0].Where(c => !char.IsControl(c)).Take(48))
                : Translate($"{names.Length} 台", $"{names.Length} server(s)");
            string result = kind switch
            {
                TrayNoticeKind.DeploymentSuccess => Translate("部署成功", "Deployment succeeded"),
                TrayNoticeKind.DeploymentFailure => Translate("部署失败，请查看运行日志", "Deployment failed. Check the activity log."),
                TrayNoticeKind.Transfer => Translate("文件传输完成", "Transfer completed"),
                TrayNoticeKind.Disconnect => Translate("连接断开", "Disconnected"),
                _ => Translate("连接恢复", "Reconnected")
            };
            messages.Add(subject + " · " + result);
        }
        pending.Clear();
        return first == null ? null : new TrayNotice(first.Value, string.Join("\n", messages));
    }
}
