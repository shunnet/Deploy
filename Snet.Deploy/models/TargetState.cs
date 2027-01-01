namespace Snet.Deploy;

/// <summary>服务器的会话状态和当前互斥操作。调度、断线处理及菜单可用性均与界面语言无关。</summary>
public enum TargetState
{
    /// <summary>等待连接。</summary>
    Pending,
    /// <summary>心跳中断或连接已失效。</summary>
    Offline,
    /// <summary>操作已完成。</summary>
    Completed,
    /// <summary>操作已被取消。</summary>
    Cancelled,
    /// <summary>正在部署应用。</summary>
    Deploying,
    /// <summary>本次部署失败。</summary>
    DeploymentFailed,
    /// <summary>当前操作失败。</summary>
    Failed,
    /// <summary>正在连接服务器。</summary>
    Connecting,
    /// <summary>正在传输文件。</summary>
    Transferring,
    /// <summary>正在修改远端文件或挂载点。</summary>
    ManagingFiles,
    /// <summary>正在解压远端文件。</summary>
    Extracting,
    /// <summary>正在试用或确认网卡配置。</summary>
    ConfiguringNetwork,
    /// <summary>已验证服务器连接。</summary>
    Connected,
    /// <summary>正在执行部署预检。</summary>
    Checking,
    /// <summary>部署预检已通过。</summary>
    Ready,
    /// <summary>部署及健康检查已通过。</summary>
    Deployed,
    /// <summary>正在回滚已部署的版本。</summary>
    Restoring,
    /// <summary>正在启动服务。</summary>
    StartService,
    /// <summary>正在停止服务。</summary>
    StopService,
    /// <summary>正在重启服务。</summary>
    RestartService,
    /// <summary>正在刷新服务配置。</summary>
    ReloadService,
    /// <summary>正在重载 systemd 配置。</summary>
    ReloadSystemd,
    /// <summary>正在启用服务自启动。</summary>
    EnableService,
    /// <summary>正在禁用服务自启动。</summary>
    DisableService,
    /// <summary>正在读取服务状态。</summary>
    ServiceStatus,
    /// <summary>正在监视服务状态。</summary>
    WatchService,
    /// <summary>正在订阅服务日志。</summary>
    FollowLogs,
    /// <summary>正在读取最近服务日志。</summary>
    RecentLogs,
    /// <summary>正在只读核对部署包与当前版本的文件差异。</summary>
    Comparing,
    /// <summary>只读检查未完成的服务切换，尚未获得恢复授权。</summary>
    InspectingRelease
}
