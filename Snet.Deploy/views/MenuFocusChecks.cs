using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;

namespace Snet.Deploy;

/// <summary>在演示命令台复现输入框延迟恢复焦点与新菜单同时出现的情况。</summary>
internal static class MenuFocusChecks
{
    /// <summary>验证菜单模式和独立弹层都能阻止迟到的输入定位，关闭后仍允许正常返回命令行。</summary>
    /// <param name="panel">已连接演示会话且输入框可用的命令台。</param>
    /// <returns>两个菜单分别打开、检查并关闭后的任务。</returns>
    internal static async Task RunAsync(TerminalPanel panel)
    {
        var input = panel.TerminalInput;
        var restore = panel.QuickPane.ReturnToInput ?? throw new InvalidOperationException("Missing terminal focus callback");
        if (!input.IsVisible || !input.IsEnabled)
            throw new InvalidOperationException("Terminal input unavailable for menu focus test");

        var menu = new ContextMenu { PlacementTarget = panel, Placement = PlacementMode.Center };
        var item = new Ui.MenuItem { Header = "SSH" };
        menu.Items.Add(item);
        try
        {
            menu.IsOpen = true;
            await MenuPreviewChecks.WaitAsync("Terminal context menu", () => menu.IsOpen && item.IsVisible,
                () => $"open={menu.IsOpen}, item={item.IsVisible}");
            await panel.Dispatcher.InvokeAsync(restore, DispatcherPriority.Input);
            await MenuPreviewChecks.WaitAsync("Terminal cannot steal menu focus",
                () => menu.IsOpen && item.IsVisible && !MenuFocus.CanRestore(input),
                () => $"open={menu.IsOpen}, mode={InputManager.Current.IsInMenuMode}");
        }
        finally { menu.IsOpen = false; }

        await MenuPreviewChecks.WaitAsync("Terminal context menu closed", () => !menu.IsVisible && !InputManager.Current.IsInMenuMode,
            () => $"visible={menu.IsVisible}, mode={InputManager.Current.IsInMenuMode}");
        var action = new Ui.Button { Content = "SSH" };
        var popup = new Popup
        {
            PlacementTarget = panel, Placement = PlacementMode.Center, StaysOpen = false,
            Child = action
        };
        try
        {
            popup.IsOpen = true;
            await MenuPreviewChecks.PopupAsync(popup);
            bool hadFocus = action.Focus();
            await panel.Dispatcher.InvokeAsync(restore, DispatcherPriority.Input);
            if (!popup.IsOpen || MenuFocus.CanRestore(input) || hadFocus && !action.IsKeyboardFocusWithin)
                throw new InvalidOperationException("Terminal focus ignored an open popup");
        }
        finally { popup.IsOpen = false; }

        await MenuPreviewChecks.PopupAsync(popup, false);
        restore();
        if (Window.GetWindow(panel)?.IsActive == true && !input.IsKeyboardFocusWithin)
            throw new InvalidOperationException("Closed popup blocked terminal focus");
    }
}
