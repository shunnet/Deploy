namespace Snet.Deploy;

/// <summary>托盘图标的主状态，按异常、部署、文件传输、在线及空闲的顺序选择。</summary>
internal enum TrayIndicator
{
    Idle,
    Online,
    Transfer,
    Deploying,
    Error
}
