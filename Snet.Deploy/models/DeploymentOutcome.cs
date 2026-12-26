namespace Snet.Deploy;

/// <summary>本次会话的最近部署结果，连接、预检和服务管理不改变它。</summary>
public enum DeploymentOutcome
{
    /// <summary>尚未部署。</summary>
    None,
    /// <summary>当前正在部署。</summary>
    Running,
    /// <summary>所有关联包均已部署。</summary>
    Succeeded,
    /// <summary>有包部署失败，可通过批量重试处理。</summary>
    Failed,
    /// <summary>用户已取消本次部署。</summary>
    Cancelled
}
