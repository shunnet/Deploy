using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;

namespace Snet.Deploy;

/// <summary>协调同一面板中的两个单层菜单，保证定位、键盘焦点和鼠标捕获跟随当前操作。</summary>
internal sealed class PanelMenu
{
    readonly FrameworkElement owner;
    readonly Popup first;
    readonly Popup second;

    /// <summary>仅在所属面板内处理按键。页面隐藏或切换服务器时同步释放两个弹层。</summary>
    /// <param name="owner">持有两个菜单的面板。</param>
    /// <param name="first">第一个菜单。</param>
    /// <param name="second">第二个菜单。</param>
    internal PanelMenu(FrameworkElement owner, Popup first, Popup second)
    {
        this.owner = owner;
        this.first = first;
        this.second = second;
        owner.PreviewKeyDown += OnMenuKey;
        owner.DataContextChanged += (_, _) => Close();
        owner.IsVisibleChanged += (_, _) =>
        {
            if (!owner.IsVisible)
                Close();
        };
        foreach (var popup in new[] { first, second })
        {
            popup.Child.PreviewKeyDown += OnMenuKey;
            popup.Closed += (_, _) =>
            {
                if (!popup.IsOpen)
                    popup.ClearValue(Popup.PlacementTargetProperty);
            };
            KeyboardNavigation.SetTabNavigation(popup.Child, KeyboardNavigationMode.Cycle);
            KeyboardNavigation.SetDirectionalNavigation(popup.Child, KeyboardNavigationMode.Cycle);
        }
    }

    /// <summary>键盘菜单优先贴近选中行，虚拟化尚未生成容器时回退到列表。</summary>
    /// <param name="list">命令、文件或队列列表。</param>
    /// <returns>当前可见的行或列表。</returns>
    internal static FrameworkElement Selection(ListView list) =>
        list.SelectedIndex >= 0 && list.ItemContainerGenerator.ContainerFromIndex(list.SelectedIndex) is ListViewItem { IsVisible: true } row ? row : list;

    /// <summary>菜单操作期间阻止下层列表响应回车、删除和导航键。</summary>
    internal bool IsOpen => first.IsOpen || second.IsOpen;

    /// <summary>仅右键使用实际指针坐标，键盘或按钮使用对应控件作为定位和焦点返回目标。</summary>
    /// <param name="popup">即将打开的菜单。</param>
    /// <param name="anchor">触发菜单的控件。</param>
    /// <param name="atPointer">是否由鼠标右键触发。</param>
    internal void Show(Popup popup, FrameworkElement anchor, bool atPointer = false)
    {
        if (popup.IsOpen || !owner.IsVisible)
            return;
        var previous = popup == first ? second : first;
        previous.IsOpen = false;
        popup.PlacementTarget = anchor;
        popup.Placement = atPointer ? PlacementMode.MousePoint : PlacementMode.Bottom;
        popup.IsOpen = true;
        owner.Dispatcher.InvokeAsync(() =>
        {
            if (popup.IsOpen && popup.PlacementTarget == anchor && popup.Child is FrameworkElement menu &&
                MenuFocus.CanRestore(menu, owner) && !menu.IsKeyboardFocusWithin)
                menu.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
        }, DispatcherPriority.Input);
    }

    /// <summary>关闭时不抢回焦点，避免与下一次外部点击或对话框冲突。</summary>
    internal void Close() => first.IsOpen = second.IsOpen = false;

    /// <summary>只在用户按下 Esc 时将焦点归还原控件，不把退出键透传给文件列表。</summary>
    /// <param name="sender">面板或弹出层内容。</param>
    /// <param name="e">当前按键。</param>
    void OnMenuKey(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape || !IsOpen)
            return;
        e.Handled = true;
        var popup = first.IsOpen ? first : second;
        var anchor = popup.PlacementTarget as FrameworkElement;
        popup.IsOpen = false;
        owner.Dispatcher.InvokeAsync(() =>
        {
            if (!IsOpen && owner.IsVisible && anchor != null && MenuFocus.CanRestore(anchor))
                anchor.Focus();
        }, DispatcherPriority.Input);
    }
}
