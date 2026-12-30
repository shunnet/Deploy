using System.Windows.Threading;

namespace Snet.Deploy;

/// <summary>只在实际操作完成或连接变化时启动短时合并，不引入常驻轮询。</summary>
internal sealed partial class MainWindowModel
{
    TrayNoticeBatch? trayNotices;
    DispatcherTimer? trayNoticeTimer;

    /// <summary>由工作台在 UI 线程发出，主窗口负责向系统托盘显示。</summary>
    internal event Action<TrayNotice>? TrayNoticeRaised;

    /// <summary>记录已确认的状态变化。固定合并窗口避免连续完成的任务让通知无限推迟。</summary>
    /// <param name="target">发生状态变化的服务器。</param>
    /// <param name="kind">已确认的事件种类。</param>
    void QueueTrayNotice(Target target, TrayNoticeKind kind)
    {
        if (closing || preview || TrayNoticeRaised == null)
            return;
        trayNotices ??= new TrayNoticeBatch();
        if (!trayNotices.Add(target, kind, TraySettings))
            return;
        if (trayNoticeTimer == null)
        {
            trayNoticeTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };
            trayNoticeTimer.Tick += (_, _) =>
            {
                trayNoticeTimer.Stop();
                if (trayNotices.Take(TraySettings) is { } notice && !closing)
                    TrayNoticeRaised?.Invoke(notice);
            };
        }
        trayNoticeTimer.Start();
    }

    /// <summary>退出时停止等待中的通知，释放主窗订阅及尚未发出的批次。</summary>
    internal void StopTrayNotices()
    {
        trayNoticeTimer?.Stop();
        trayNoticeTimer = null;
        trayNotices = null;
        TrayNoticeRaised = null;
    }
}
