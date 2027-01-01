using System.Diagnostics;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;

namespace Snet.Deploy;

/// <summary>离线交互验证共用的菜单生命周期检查，不替用户重开已经关闭的弹层。</summary>
internal static class MenuPreviewChecks
{
    /// <summary>等待绑定、布局和输入队列完成，要求状态连续稳定，保留第一次意外关闭的证据。</summary>
    /// <param name="name">菜单及本次操作。</param>
    /// <param name="ready">检查真实控件与模型是否同时就绪。</param>
    /// <param name="details">失败时补充弹层和当前行的状态。</param>
    /// <returns>界面稳定后完成的任务，超时或状态丢失时失败。</returns>
    internal static async Task WaitAsync(string name, Func<bool> ready, Func<string> details)
    {
        var clock = Stopwatch.StartNew();
        long? since = null;
        while (clock.Elapsed < TimeSpan.FromSeconds(3))
        {
            await Dispatcher.Yield(DispatcherPriority.ContextIdle);
            if (ready())
            {
                since ??= clock.ElapsedMilliseconds;
                if (clock.ElapsedMilliseconds - since >= 150)
                    return;
            }
            else if (since != null)
                break;
            await Task.Delay(25);
        }
        throw new InvalidOperationException($"{name}: {(since == null ? "not ready" : "lost state")}, {details()}, " +
            $"active={Application.Current.MainWindow?.IsActive}, focus={Keyboard.FocusedElement?.GetType().Name}, " +
            $"capture={Mouse.Captured?.GetType().Name}, elapsed={clock.ElapsedMilliseconds}ms");
    }

    /// <summary>等待真实弹出内容加载或关闭动画结束，防止相邻弹层在同一轮输入中争用鼠标捕获。</summary>
    /// <param name="popup">当前菜单的弹层。</param>
    /// <param name="open">预期的展开状态。</param>
    /// <returns>弹层与可见内容一致后的任务。</returns>
    internal static Task PopupAsync(Popup popup, bool open = true) =>
        WaitAsync($"{popup.Name} open={open}", () => popup.IsOpen == open && (open
            ? popup.Child is FrameworkElement { IsLoaded: true, IsVisible: true, ActualWidth: > 0, ActualHeight: > 0 }
            : popup.Child?.IsVisible != true), () => $"open={popup.IsOpen}, visible={popup.Child?.IsVisible}");

    /// <summary>验证 WPF-UI 模板内的真实弹层和双向绑定，而不只检查打开命令。</summary>
    /// <param name="menu">所属的浮层控件。</param>
    /// <param name="open">预期的展开状态。</param>
    /// <returns>布局已稳定的底层弹出窗口。</returns>
    internal static async Task<Popup> FlyoutAsync(Ui.Flyout menu, bool open = true)
    {
        menu.ApplyTemplate();
        var popup = (Popup)menu.Template.FindName("PART_Popup", menu);
        await PopupAsync(popup, open);
        if (menu.IsOpen != open || (menu.Content is FrameworkElement { IsVisible: true }) != open)
            throw new InvalidOperationException($"Flyout {menu.Name} binding out of sync: open={menu.IsOpen}, popup={popup.IsOpen}");
        if (open)
            CheckSpacing((Panel)menu.Content);
        return popup;
    }

    /// <summary>量取标题线、首末操作行和内框之间的实际距离，避免面板与行外距重复计算。</summary>
    /// <param name="menu">工作台中已展开且完成布局的操作菜单。</param>
    static void CheckSpacing(Panel menu)
    {
        var heading = (Border)menu.Children[0];
        var actions = PreviewChecks.Descendants(menu).OfType<Ui.Button>().Where(button => button.IsVisible).ToArray();
        if (actions.Length == 0 || heading.BorderThickness != new Thickness(0, 0, 0, 1) ||
            Math.Abs(heading.ActualWidth - menu.ActualWidth) > 1)
            throw new InvalidOperationException("Menu heading divider or actions missing");
        var first = actions[0].TransformToAncestor(menu).TransformBounds(new Rect(actions[0].RenderSize));
        double top = first.Top - heading.TranslatePoint(new Point(0, heading.ActualHeight), menu).Y;
        double right = menu.ActualWidth - first.Right;
        // 服务器长菜单的末行可被视口裁剪，改测滚动视口边缘与行外距。
        double bottom = menu.ActualHeight - actions[^1].TranslatePoint(new Point(0, actions[^1].ActualHeight), menu).Y;
        if (menu.Children[1] is Ui.ListView list && ItemsControl.ContainerFromElement(list, actions[0]) is ListViewItem row)
            bottom = menu.ActualHeight - list.TranslatePoint(new Point(0, list.ActualHeight), menu).Y + row.Margin.Bottom;
        double[] gaps = [first.Left, top, right, bottom];
        if (gaps.Any(gap => Math.Abs(gap - 4) > 1) || gaps.Max() - gaps.Min() > 1)
            throw new InvalidOperationException($"Menu insets: {string.Join(", ", gaps)}");
    }
}
