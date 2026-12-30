using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace Snet.Deploy;

/// <summary>展示分页与分组视图，拖动只传递工作台内存中的行标识。</summary>
public partial class ServerList : UserControl
{
    const string DragFormat = "Snet.Deploy.ServerGroupMove";
    ServerRowViewModel? candidate;
    ServerRowViewModel? moving;
    Point press;

    /// <summary>加载服务器列表模板。</summary>
    public ServerList() => InitializeComponent();

    /// <summary>右键点击整行时复用更多菜单，不改变当前服务器。输入框保留原有右键编辑能力。</summary>
    /// <param name="sender">树标题行。</param>
    /// <param name="args">右键抬起事件。</param>
    void OnGroupMenu(object sender, MouseButtonEventArgs args)
    {
        if (args.ChangedButton == MouseButton.Right && sender is FrameworkElement { DataContext: ServerGroupNode { IsRenaming: false } node })
        {
            args.Handled = true;
            node.MenuCommand.Execute(null);
        }
    }

    /// <summary>按标准键盘操作打开菜单或编辑名称，不拦截输入法组合和按钮空格键。</summary>
    /// <param name="sender">当前键盘焦点所在的树标题行。</param>
    /// <param name="args">按键事件。</param>
    void OnGroupKey(object sender, KeyEventArgs args)
    {
        if (sender is not FrameworkElement { DataContext: ServerGroupNode node })
            return;
        var command = (args.Key, Keyboard.Modifiers, node.IsRenaming) switch
        {
            (Key.F2, ModifierKeys.None, false) => (ICommand)node.RenameCommand,
            (Key.Apps, ModifierKeys.None, false) or (Key.F10, ModifierKeys.Shift, false) => node.MenuCommand,
            (Key.Enter, ModifierKeys.None, true) when args.OriginalSource is TextBox => node.ApplyCommand,
            (Key.Escape, ModifierKeys.None, true) => node.CancelCommand,
            _ => null
        };
        if (command == null)
            return;
        args.Handled = true;
        if (!args.IsRepeat && command.CanExecute(null))
            command.Execute(null);
        if (args.Key == Key.Escape)
            FocusGroup(node);
    }

    /// <summary>列表展平后恢复原组的键盘焦点，允许直接按 F2。</summary>
    /// <param name="sender">分组展开按钮。</param>
    /// <param name="args">单击事件。</param>
    void OnGroupToggle(object sender, RoutedEventArgs args)
    {
        if (sender is FrameworkElement { DataContext: ServerGroupNode node })
            FocusGroup(node);
    }

    /// <summary>延迟到列表容器更新完成，仅定位尚未被回收的对应组。</summary>
    /// <param name="node">准备恢复焦点的节点。</param>
    void FocusGroup(ServerGroupNode node) => Dispatcher.InvokeAsync(() =>
    {
        if (!node.IsRenaming && !node.MenuOpen && Servers.ItemContainerGenerator.ContainerFromItem(node) is ListViewItem row &&
            MenuFocus.CanRestore(row))
            row.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
    }, System.Windows.Threading.DispatcherPriority.Input);

    /// <summary>名称输入框渲染后定位并全选，避免菜单关闭时抢夺焦点。</summary>
    /// <param name="sender">行内名称输入框。</param>
    /// <param name="args">输入框可见性变化。</param>
    void OnRenameVisible(object sender, DependencyPropertyChangedEventArgs args)
    {
        if (args.NewValue is true && sender is TextBox input)
            Dispatcher.InvokeAsync(() =>
            {
                if (input is { IsVisible: true, DataContext: ServerGroupNode { IsRenaming: true } })
                {
                    if (MenuFocus.CanRestore(input))
                        input.Focus();
                    input.SelectAll();
                }
            }, System.Windows.Threading.DispatcherPriority.Input);
    }

    /// <summary>键盘打开菜单时焦点进入首个可用命令。</summary>
    /// <param name="sender">菜单内容容器。</param>
    /// <param name="args">弹层可见性变化。</param>
    void OnGroupMenuVisible(object sender, DependencyPropertyChangedEventArgs args)
    {
        if (args.NewValue is true && sender is FrameworkElement { DataContext: ServerGroupNode node } menu)
            Dispatcher.InvokeAsync(() =>
            {
                // 行可能在等待输入优先级期间被回收，已关闭的弹层不能抢走下一个菜单的焦点。
                if (node.MenuOpen && ReferenceEquals(menu.DataContext, node) && !menu.IsKeyboardFocusWithin &&
                    MenuFocus.CanRestore(menu, this))
                    menu.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
            }, System.Windows.Threading.DispatcherPriority.Input);
    }

    /// <summary>退出浮层并把焦点还给所属组。</summary>
    /// <param name="sender">浮层内容。</param>
    /// <param name="args">来自菜单的按键事件。</param>
    void OnMenuKey(object sender, KeyEventArgs args)
    {
        if (args.Key == Key.Escape && sender is FrameworkElement { DataContext: ServerGroupNode node })
        {
            args.Handled = true;
            node.MenuOpen = false;
            FocusGroup(node);
        }
    }

    /// <summary>关闭被虚拟化回收或已切换视图的行菜单。</summary>
    /// <param name="sender">被卸载的标题。</param>
    /// <param name="args">卸载事件。</param>
    void OnGroupUnloaded(object sender, RoutedEventArgs args)
    {
        if (sender is FrameworkElement { DataContext: ServerGroupNode { MenuOpen: true } node })
            node.MenuOpen = false;
    }

    /// <summary>显示分组编辑器时将输入焦点定位至路径末尾。</summary>
    /// <param name="sender">编辑框。</param>
    /// <param name="args">最新的可见性。</param>
    void OnGroupInputVisible(object sender, DependencyPropertyChangedEventArgs args)
    {
        if (args.NewValue is true)
            Dispatcher.InvokeAsync(() =>
            {
                if (!MenuFocus.CanRestore(GroupPathInput))
                    return;
                GroupPathInput.Focus();
                GroupPathInput.CaretIndex = GroupPathInput.Text.Length;
            }, System.Windows.Threading.DispatcherPriority.Input);
    }

    /// <summary>仅记录名称和状态区域的拖动起点，保留按钮单击与选中行为。</summary>
    /// <param name="sender">服务器列表。</param>
    /// <param name="args">鼠标左键按下事件。</param>
    void OnStartDrag(object sender, MouseButtonEventArgs args)
    {
        candidate = null;
        if (DataContext is not MainWindowModel { TreeMode: true })
            return;
        for (var item = args.OriginalSource as DependencyObject; item is Visual && item != Servers; item = VisualTreeHelper.GetParent(item))
        {
            if (item is ButtonBase)
                return;
            if (item is ListViewItem { DataContext: ServerRowViewModel row })
            {
                candidate = row;
                press = args.GetPosition(Servers);
                return;
            }
        }
    }

    /// <summary>达到系统拖动距离才进入移动模式。系统剪贴板只携带非敏感标记。</summary>
    /// <param name="sender">服务器列表。</param>
    /// <param name="args">鼠标移动事件。</param>
    void OnDrag(object sender, MouseEventArgs args)
    {
        if (candidate == null || args.LeftButton != MouseButtonState.Pressed)
            return;
        var delta = args.GetPosition(Servers) - press;
        if (Math.Abs(delta.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(delta.Y) < SystemParameters.MinimumVerticalDragDistance)
            return;
        moving = candidate;
        candidate = null;
        try { DragDrop.DoDragDrop(Servers, new DataObject(DragFormat, "move"), DragDropEffects.Move); }
        catch (System.Runtime.InteropServices.COMException) { /* 拖放服务被桌面打断，不提交任何变更。 */ }
        finally { moving = null; }
    }

    /// <summary>仅识别来自同一窗口且工作台允许的分组操作。</summary>
    /// <param name="args">拖放事件。</param>
    /// <returns>允许移动时返回分组节点。</returns>
    ServerGroupNode? Destination(DragEventArgs args) =>
        moving != null && args.Data.GetDataPresent(DragFormat, false) && args.OriginalSource is DependencyObject hit &&
        ItemsControl.ContainerFromElement(Servers, hit) is ListViewItem { DataContext: ServerGroupNode group } &&
        DataContext is MainWindowModel owner && owner.CanMoveServer(moving, group) ? group : null;

    /// <summary>使用系统鼠标反馈提示可放置目标。</summary>
    /// <param name="sender">服务器列表。</param>
    /// <param name="args">拖动悬停事件。</param>
    void OnDragOverGroup(object sender, DragEventArgs args)
    {
        args.Effects = Destination(args) == null ? DragDropEffects.None : DragDropEffects.Move;
        args.Handled = true;
    }

    /// <summary>对有效的工作台内拖动派发一次分组变更。</summary>
    /// <param name="sender">服务器列表。</param>
    /// <param name="args">拖放完成事件。</param>
    void OnDropGroup(object sender, DragEventArgs args)
    {
        args.Handled = true;
        args.Effects = DragDropEffects.None;
        if (moving is { } row && Destination(args) is { } group && DataContext is MainWindowModel owner)
        {
            args.Effects = DragDropEffects.Move;
            _ = owner.MoveServerAsync(row, group);
        }
    }
}
