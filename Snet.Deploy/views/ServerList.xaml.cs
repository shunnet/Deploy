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

    /// <summary>显示分组编辑器时将输入焦点定位至路径末尾。</summary>
    /// <param name="sender">编辑框。</param>
    /// <param name="args">最新的可见性。</param>
    void OnGroupInputVisible(object sender, DependencyPropertyChangedEventArgs args)
    {
        if (args.NewValue is true)
            Dispatcher.InvokeAsync(() =>
            {
                if (!GroupPathInput.IsVisible)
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
