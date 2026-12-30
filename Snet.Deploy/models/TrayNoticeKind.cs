namespace Snet.Deploy;

/// <summary>仅由真实任务结果或连接状态变化触发的通知类别。</summary>
internal enum TrayNoticeKind
{
    DeploymentSuccess,
    DeploymentFailure,
    Transfer,
    Disconnect,
    Reconnect
}
