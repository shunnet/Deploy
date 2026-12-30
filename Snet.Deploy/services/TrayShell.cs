using System.Runtime.InteropServices;

namespace Snet.Deploy;

/// <summary>仅对 Snet 已注册的图标调用 NIM_MODIFY，核对可用性并发送 Windows 通知。</summary>
[StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
internal sealed class TrayShell
{
    readonly int size = Marshal.SizeOf<TrayShell>();
    readonly nint window;
    readonly int iconId;
    readonly uint flags;
    readonly uint callback;
    readonly nint image;
    [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
    readonly string tooltip = "";
    readonly uint state;
    readonly uint stateMask;
    [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
    readonly string message;
    readonly uint version;
    [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
    readonly string title;
    readonly uint informationFlags;
    readonly Guid guid;
    readonly nint balloon;

    /// <summary>用 Snet 回调窗口和图标编号构造通知，不替换其图标或鼠标回调。</summary>
    /// <param name="handle">Snet 图标回调窗口。</param>
    /// <param name="id">Snet 分配的图标编号。</param>
    /// <param name="notice">为空时只检查图标是否仍存在。</param>
    internal TrayShell(nint handle, int id, TrayNotice? notice = null)
    {
        window = handle;
        iconId = id;
        flags = notice == null ? 0u : 0x10u;
        message = Limit(notice?.Message ?? "", 255);
        title = notice == null ? "" : "Snet.Deploy · " + (notice.Kind switch
        {
            TrayNoticeKind.DeploymentSuccess => Translate("部署完成", "Deployment completed"),
            TrayNoticeKind.DeploymentFailure => Translate("部署失败", "Deployment failed"),
            TrayNoticeKind.Transfer => Translate("文件传输", "File transfer"),
            TrayNoticeKind.Disconnect => Translate("连接中断", "Disconnected"),
            _ => Translate("连接恢复", "Reconnected")
        });
        informationFlags = notice?.Kind is TrayNoticeKind.DeploymentFailure or TrayNoticeKind.Disconnect ? 2u : 1u;
    }

    /// <summary>按系统缓冲区截断并避免切断 UTF-16 代理对。</summary>
    /// <param name="text">提示或正文。</param>
    /// <param name="max">系统允许的字符数。</param>
    /// <returns>可以安全封送的字符串。</returns>
    internal static string Limit(string text, int max) => text.Length <= max ? text :
        text[..(char.IsHighSurrogate(text[max - 2]) ? max - 2 : max - 1)] + "…";

    /// <summary>操作已经注册的同一个图标。</summary>
    /// <returns>Shell 是否确认该图标存在并接受本次变更。</returns>
    internal bool Send() => window != 0 && Notify(1, this);

    /// <summary>调用 Windows 通知区域接口。</summary>
    /// <param name="operation">NIM_MODIFY。</param>
    /// <param name="data">当前用户的图标通知数据。</param>
    /// <returns>Shell 返回的成功标记。</returns>
    [DllImport("shell32.dll", EntryPoint = "Shell_NotifyIconW", ExactSpelling = true)]
    static extern bool Notify(uint operation, [In] TrayShell data);

    /// <summary>取得资源管理器重建任务栏时的广播消息编号。</summary>
    /// <param name="name">系统消息名称。</param>
    /// <returns>当前会话的消息编号。</returns>
    [DllImport("user32.dll", EntryPoint = "RegisterWindowMessageW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    internal static extern uint RegisterMessage(string name);
}
