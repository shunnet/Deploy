using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;

namespace Snet.Deploy;

/// <summary>负责快捷命令的焦点、拖动、弹出菜单和窗口边界，不直接操作 SSH。</summary>
public partial class QuickPanel : UserControl
{
    private QuickItem? pressed;
    private Point origin;
    private bool doubleClick;
    private Guid? lastClick;
    private QuickCommand? dragging;

    /// <summary>只在命令成功填入后移动输入焦点。</summary>
    internal Action? ReturnToInput { get; set; }

    /// <summary>挂载窗口服务，切换模型时解除旧委托。</summary>
    public QuickPanel()
    {
        InitializeComponent();
        DataContextChanged += (_, args) =>
        {
            if (args.OldValue is QuickPanelViewModel old && old.ChooseJson?.Target == this)
            {
                old.ShowDialog = null;
                old.ChooseJson = null;
            }
            if (args.NewValue is QuickPanelViewModel current)
            {
                current.ShowDialog = model => new QuickDialog(Window.GetWindow(this), model).ShowDialog() == true;
                current.ChooseJson = ChoosePath;
            }
        };
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible) return;
            lastClick = null;
            CloseMenus();
            if (DataContext is QuickPanelViewModel panel) panel.CancelRead();
        };
    }

    /// <summary>使用系统文件选择器，不复用服务器清单的默认文件名。</summary>
    /// <param name="save">选择导出目标。</param>
    /// <returns>确认后的本地路径或取消。</returns>
    private string? ChoosePath(bool save)
    {
        FileDialog picker = save ? new SaveFileDialog { FileName = "snet-commands.json" } : new OpenFileDialog();
        picker.Filter = "JSON|*.json";
        return picker.ShowDialog(Window.GetWindow(this)) == true ? picker.FileName : null;
    }

    /// <summary>等待可见性更新后聚焦搜索框。</summary>
    internal void FocusSearch() => Dispatcher.InvokeAsync(() =>
    {
        if (IsVisible && QuickSearch.Focus()) QuickSearch.SelectAll();
    }, DispatcherPriority.Input);

    /// <summary>定位命令行，排除独立的更多按钮。</summary>
    /// <param name="source">原始鼠标事件源。</param>
    /// <returns>当前可交互的命令行。</returns>
    private static QuickItem? FindRow(object source)
    {
        for (var node = source as DependencyObject; node is Visual; node = VisualTreeHelper.GetParent(node))
        {
            if (node is Ui.Button) return null;
            if (node is ListViewItem row) return row.DataContext as QuickItem;
        }
        return null;
    }

    /// <summary>记录当前按下位置。拖动完成之前不填充命令。</summary>
    /// <param name="sender">命令列表。</param>
    /// <param name="e">按下事件。</param>
    private void BeginItem(object sender, MouseButtonEventArgs e)
    {
        pressed = FindRow(e.OriginalSource);
        origin = e.GetPosition(Items);
        doubleClick = e.ClickCount == 2 && lastClick != null && pressed?.Command?.Id == lastClick;
        lastClick = null;
    }

    /// <summary>释放时核对同一行，避免拖动或上下文按钮触发命令。</summary>
    /// <param name="sender">命令列表。</param>
    /// <param name="e">释放事件。</param>
    private async void UseItem(object sender, MouseButtonEventArgs e)
    {
        var item = pressed;
        pressed = null;
        if (item == null || !ReferenceEquals(item, FindRow(e.OriginalSource))) return;
        lastClick = item.Command?.Id;
        if (DataContext is QuickPanelViewModel panel && await panel.UseAsync(item, doubleClick) && IsVisible)
            ReturnToInput?.Invoke();
    }

    /// <summary>回车只填入，Shift+F10 打开条目菜单。</summary>
    /// <param name="sender">列表。</param>
    /// <param name="e">键盘操作。</param>
    private async void HandleItemKey(object sender, KeyEventArgs e)
    {
        if (Items.SelectedItem is not QuickItem item || e.IsRepeat) return;
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            if (DataContext is QuickPanelViewModel panel && await panel.UseAsync(item, false) && IsVisible)
                ReturnToInput?.Invoke();
        }
        else if (e.Key == Key.Apps || e.Key == Key.F10 && Keyboard.Modifiers == ModifierKeys.Shift)
        {
            e.Handled = true;
            ShowMenu(item);
        }
    }

    /// <summary>使用进程内来源判断拖动，不解析外部拖放数据。</summary>
    /// <param name="sender">列表。</param>
    /// <param name="e">鼠标移动。</param>
    private void DragItem(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || pressed?.Command is not { } command ||
            DataContext is not QuickPanelViewModel { Filter: "all", Query.Length: 0 }) return;
        var delta = e.GetPosition(Items) - origin;
        if (Math.Abs(delta.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(delta.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        pressed = null;
        dragging = command;
        try { DragDrop.DoDragDrop(Items, new DataObject("Snet.Deploy.Quick", command.Id.ToString()), DragDropEffects.Move); }
        finally { dragging = null; }
    }

    /// <summary>行内拖动调整组内顺序或转组。</summary>
    /// <param name="sender">命令列表。</param>
    /// <param name="e">放置事件。</param>
    private void DropItem(object sender, DragEventArgs e)
    {
        if (dragging != null && FindRow(e.OriginalSource) is { } row && DataContext is QuickPanelViewModel panel)
        {
            e.Handled = true;
            panel.Move(dragging, row);
        }
    }

    /// <summary>显示目录级菜单。</summary>
    /// <param name="sender">更多按钮。</param>
    /// <param name="e">点击事件。</param>
    private void OpenLibraryMenu(object sender, RoutedEventArgs e)
    {
        ItemMenu.IsOpen = false;
        LibraryMenu.IsOpen = true;
    }

    /// <summary>通过行尾按钮打开条目菜单。</summary>
    /// <param name="sender">条目级按钮。</param>
    /// <param name="e">点击事件。</param>
    private void OpenItemMenu(object sender, RoutedEventArgs e) => ShowMenu(((FrameworkElement)sender).DataContext as QuickItem);

    /// <summary>右键菜单不触发预填或执行。</summary>
    /// <param name="sender">命令列表。</param>
    /// <param name="e">右键事件。</param>
    private void ShowItemMenu(object sender, MouseButtonEventArgs e) => ShowMenu(FindRow(e.OriginalSource));

    /// <summary>对当前行锁定操作对象。</summary>
    /// <param name="row">待操作的命令行。</param>
    private void ShowMenu(QuickItem? row)
    {
        if (row?.Command == null || DataContext is not QuickPanelViewModel panel) return;
        LibraryMenu.IsOpen = false;
        Items.SelectedItem = row;
        panel.Selected = row.Command;
        ItemMenu.IsOpen = true;
    }

    /// <summary>点击菜单项后立即释放鼠标捕获。</summary>
    /// <param name="sender">菜单项。</param>
    /// <param name="e">当前事件。</param>
    private void CloseMenu(object sender, RoutedEventArgs e) => CloseMenus();

    /// <summary>隐藏视图前关闭两个弹出菜单。</summary>
    private void CloseMenus() => ItemMenu.IsOpen = LibraryMenu.IsOpen = false;
}
