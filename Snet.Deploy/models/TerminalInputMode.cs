namespace Snet.Deploy;

/// <summary>控制命令与交互认证使用的输入通道，防止口令进入普通命令行。</summary>
internal enum TerminalInputMode
{
    /// <summary>普通命令行和本次会话的历史记录。</summary>
    Command,

    /// <summary>已识别 sudo 提示，等待用户在独立密码框中手动应答。</summary>
    Sudo,

    /// <summary>无法确认类型的凭据提示，只允许中断或重连。</summary>
    Blocked,

    /// <summary>口令或中断已提交，等到终端返回新内容再允许输入。</summary>
    Waiting
}
