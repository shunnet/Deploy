using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;

namespace Snet.Deploy;

/// <summary>记录菜单输入与关闭的先后顺序。诊断只含层级和状态，不采集菜单文本、服务器或其他窗口内容。</summary>
internal sealed partial class TrayMenu
{
    /// <summary>在当前进程显式开启诊断时附加观察器，不改变事件处理、焦点或鼠标捕获。</summary>
    void ObserveMenu()
    {
        if (Environment.GetEnvironmentVariable("SNET_DEPLOY_MENU_TRACE") != "1")
            return;
        long start = Stopwatch.GetTimestamp();
        void Record(string signal)
        {
            var elapsed = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            var handle = GetForegroundWindow();
            bool foreground = handle != 0 && HwndSource.FromHwnd(handle) != null;
            model.TrayTrace($"+{elapsed:F0} ms {signal} open={Root.IsOpen} foreground={foreground} " +
                $"focus={Root.IsKeyboardFocusWithin} capture={Root.IsMouseCaptureWithin} pointer={Root.IsMouseOver}");
        }
        Root.Opened += (_, _) =>
        {
            start = Stopwatch.GetTimestamp();
            Record("Opened");
        };
        Root.Closed += (_, _) => Record("Closed");
        Root.AddHandler(MenuItem.SubmenuOpenedEvent, new RoutedEventHandler((_, e) => Record($"Expand {Level(e)}")), true);
        Root.AddHandler(MenuItem.SubmenuClosedEvent, new RoutedEventHandler((_, e) => Record($"Collapse {Level(e)}")), true);
        Root.AddHandler(Mouse.PreviewMouseDownOutsideCapturedElementEvent, new MouseButtonEventHandler((_, _) => Record("Outside")), true);
        Root.AddHandler(Mouse.LostMouseCaptureEvent, new MouseEventHandler((_, _) =>
        {
            if (!Root.IsMouseCaptureWithin)
                Record("CaptureLost");
        }), true);
        Root.IsKeyboardFocusWithinChanged += (_, e) =>
        {
            if (e.NewValue is false)
                Record("FocusLost");
        };
        Root.PreviewKeyDown += (_, e) =>
        {
            if (e.Key is Key.Escape or Key.Enter or Key.Space)
                Record(e.Key.ToString());
        };
        Root.PreviewMouseLeftButtonDown += (_, _) => Record("Press");
    }

    /// <summary>从子菜单的逻辑所有者向根节点计算展开深度。</summary>
    /// <param name="e">菜单的路由事件。</param>
    /// <returns>包含根菜单的层数。</returns>
    static int Level(RoutedEventArgs e)
    {
        int depth = 1;
        for (var row = e.OriginalSource as MenuItem; row != null; row = ItemsControl.ItemsControlFromItemContainer(row) as MenuItem)
            depth++;
        return depth;
    }

    /// <summary>只判断前台是否为当前 WPF 进程，不激活任何窗口。</summary>
    /// <returns>当前前台窗口句柄。</returns>
    [DllImport("user32.dll")]
    static extern nint GetForegroundWindow();
}
