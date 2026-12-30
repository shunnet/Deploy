namespace Snet.Deploy;

/// <summary>工作台的托盘偏好快照，仅由本机用户明确切换开机启动时更改 Windows 启动项。</summary>
internal sealed record TrayPreferences
{
    /// <summary>点主窗口关闭按钮时是否隐藏到托盘。</summary>
    public bool CloseToTray { get; init; } = true;

    /// <summary>最小化时是否隐藏任务栏窗口并保留托盘图标。</summary>
    public bool MinimizeToTray { get; init; }

    /// <summary>当前用户是否已为此程序目录登记登录启动，读取配置时以本机实际状态为准。</summary>
    public bool StartWithWindows { get; init; }

    /// <summary>程序启动后是否优先隐藏到可用的系统托盘。</summary>
    public bool StartHidden { get; init; }

    /// <summary>是否启用托盘消息提示，关闭时保留各类通知选择。</summary>
    public bool Notifications { get; init; } = true;

    /// <summary>部署完成时是否通知。</summary>
    public bool NotifyDeploymentSuccess { get; init; } = true;

    /// <summary>部署失败时是否通知。</summary>
    public bool NotifyDeploymentFailure { get; init; } = true;

    /// <summary>文件传输结束时是否通知。</summary>
    public bool NotifyTransfer { get; init; } = true;

    /// <summary>服务器断开时是否通知。</summary>
    public bool NotifyDisconnect { get; init; } = true;

    /// <summary>服务器恢复连接时是否通知。</summary>
    public bool NotifyReconnect { get; init; } = true;

    /// <summary>是否按当前工作台状态更新托盘图标。</summary>
    public bool DynamicIcon { get; init; } = true;

    /// <summary>重复启动当前目录的程序时是否唤醒已有工作台。</summary>
    public bool SingleInstance { get; init; } = true;
}
