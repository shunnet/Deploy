using System.Windows.Controls;
using System.Windows.Input;

namespace Snet.Deploy;

/// <summary>文件视图只处理布局、拖放、快捷键与菜单定位，实际文件操作在视图模型内执行。</summary>
public partial class FilesPanel : UserControl
{
    readonly PanelMenu menus;

    /// <summary>加载主题资源和视图。</summary>
    public FilesPanel()
    {
        InitializeComponent();
        menus = new PanelMenu(this, EntryMenu, QueueMenu);
        PreviewKeyDown += PanelKey;
        foreach (var area in new UIElement[] { DirectoryBar, DirectoryPane })
        {
            area.PreviewMouseDown += DirectoryMouseButton;
            area.PreviewMouseUp += DirectoryMouseButton;
            area.CommandBindings.Add(new CommandBinding(NavigationCommands.BrowseBack, DirectoryNavigation));
            area.CommandBindings.Add(new CommandBinding(NavigationCommands.BrowseForward, DirectoryNavigation));
        }
    }

    /// <summary>当前绑定的服务器会话。</summary>
    FileBrowserViewModel? Browser => DataContext as FileBrowserViewModel;

    /// <summary>只在远程目录区域响应侧键。按下时跳转一次，释放时截断默认导航，避免重复跳转。</summary>
    /// <param name="sender">地址栏或远程目录面板。</param>
    /// <param name="e">鼠标按下或释放事件。</param>
    void DirectoryMouseButton(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton is not (MouseButton.XButton1 or MouseButton.XButton2))
            return;
        e.Handled = true;
        if (e.RoutedEvent == Mouse.PreviewMouseDownEvent)
            Browser?.BrowseCommand.Execute(e.ChangedButton == MouseButton.XButton1 ? "back" : "forward");
    }

    /// <summary>兼容将侧键映射为 Windows 浏览导航命令的鼠标驱动。</summary>
    /// <param name="sender">接收到导航命令的远程目录区域。</param>
    /// <param name="e">前进或后退命令。</param>
    void DirectoryNavigation(object sender, ExecutedRoutedEventArgs e)
    {
        e.Handled = true;
        Browser?.BrowseCommand.Execute(e.Command == NavigationCommands.BrowseBack ? "back" : "forward");
    }

    /// <summary>窄窗口收起辅助标题，矮窗口让两个列表都可操作。</summary>
    /// <param name="sender">文件视图。</param>
    /// <param name="e">实际可用尺寸。</param>
    void FitPanel(object sender, SizeChangedEventArgs e)
    {
        bool compact = e.NewSize.Height < 310;
        bool narrow = e.NewSize.Width < 630;
        // 导航栏含底线共 35，目录区域至少还要容纳一行快捷目录和上下内边距。
        bool tiny = e.NewSize.Height < 218;
        int inset = tiny ? 2 : compact ? 4 : 8;
        var padding = new Thickness(inset);
        if (!padding.Equals(Resources["FilePaneInset"]))
            Resources["FilePaneInset"] = padding;
        // 队列标题 35，首行连同上下间隔共 32，传输和暂停时保持相同高度。
        LocalHeight.Height = new(Math.Clamp((e.NewSize.Height - 72) * .32, 67 + inset * 2, 147));
        SideWidth.Width = new(narrow ? 196 : 224);
        // 空间不足时详情覆盖文件列表右侧，收起后名称和时间列恢复原宽。
        Grid.SetColumn(DiskInspector, e.NewSize.Width < 762 || compact ? 1 : 2);
        DiskInspector.Margin = compact ? new Thickness(0, -LocalHeight.Height.Value - 36, 0, 0) : new Thickness(0);
        DropWidth.Width = narrow || compact ? new GridLength(0) : SideWidth.Width;
        DropDivider.Visibility = narrow || compact ? Visibility.Collapsed : Visibility.Visible;
        DirectoryTitle.Visibility = narrow ? Visibility.Collapsed : Visibility.Visible;
        TargetUsage.Visibility = e.NewSize.Width < 790 ? Visibility.Collapsed : Visibility.Visible;
        ShortcutBar.Height = tiny ? 25 : 35;
        foreach (Ui.Button shortcut in ShortcutButtons.Children)
            shortcut.Height = tiny ? 18 : 28;
        DirectoryColumns.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>右击磁盘或分区显示详情，保持当前上传目标与文件选择。</summary>
    /// <param name="sender">用户指向的设备行。</param>
    /// <param name="e">已由磁盘面板处理的右键事件。</param>
    void InspectDisk(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: DiskNode node })
        {
            Browser?.InspectDisk(node);
            e.Handled = true;
        }
    }

    /// <summary>切换主机时关闭旧菜单与搜索输入框。</summary>
    /// <param name="sender">文件视图。</param>
    /// <param name="e">旧会话与新会话。</param>
    void ChangeSession(object sender, DependencyPropertyChangedEventArgs e)
    {
        EntryMenu.DataContext = QueueMenu.DataContext = null;
        QueueActions.DataContext = null;
        if (e.NewValue is FileBrowserViewModel model)
        {
            model.Query = "";
            FilterBox.Visibility = Visibility.Collapsed;
            PathBox.Visibility = GoButton.Visibility = Visibility.Visible;
        }
    }

    /// <summary>只接受文件资源管理器的复制操作。</summary>
    /// <param name="sender">拖放区域。</param>
    /// <param name="e">拖放数据。</param>
    void HoverFiles(object sender, DragEventArgs e)
    {
        e.Effects = Browser?.Editable == true && e.Data.GetDataPresent(DataFormats.FileDrop)
            ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    /// <summary>传入完整路径数组，目录和普通文件可混合拖入。</summary>
    /// <param name="sender">拖放区域。</param>
    /// <param name="e">文件列表。</param>
    async void DropFiles(object sender, DragEventArgs e)
    {
        e.Handled = true;
        if (Browser is { Editable: true } browser && e.Data.GetData(DataFormats.FileDrop) is string[] paths)
        {
            e.Effects = DragDropEffects.Copy;
            await browser.AddAsync(paths);
        }
    }

    /// <summary>响应行本身的明确点击，忽略重试与移除按钮，也不因队列自动选中而跳转。</summary>
    /// <param name="sender">实际点击的队列行。</param>
    /// <param name="e">鼠标释放事件。</param>
    async void LocateLocalItem(object sender, MouseButtonEventArgs e)
    {
        if (Browser is not { } browser || e.OriginalSource is not DependencyObject source ||
            sender is not ListViewItem { Content: TransferRowViewModel row } item)
            return;
        if (FromButton(source, item))
            return;
        await browser.LocateUploadAsync(row);
    }

    /// <summary>复用行内命中检查，防止在按钮交互时同时触发目录定位。</summary>
    /// <param name="source">命中的原始可视元素。</param>
    /// <param name="item">该元素所属列表行。</param>
    /// <returns>命中独立按钮时为真。</returns>
    static bool FromButton(DependencyObject source, ListViewItem item)
    {
        for (var element = source; element != null && element != item; element = element is System.Windows.Media.Visual
            ? System.Windows.Media.VisualTreeHelper.GetParent(element) : LogicalTreeHelper.GetParent(element))
            if (element is Ui.Button)
                return true;
        return false;
    }

    /// <summary>在队列行上打开独立菜单，空白处不沿用上一个任务。</summary>
    /// <param name="sender">队列列表。</param>
    /// <param name="e">鼠标事件。</param>
    void QueueContext(object sender, MouseButtonEventArgs e)
    {
        if (ItemsControl.ContainerFromElement(LocalList, (DependencyObject)e.OriginalSource) is ListViewItem item)
        {
            LocalList.SelectedItem = item.Content;
            ShowQueueMenu(null);
        }
        e.Handled = true;
    }

    /// <summary>固定右键命中的队列项，同时使各菜单项随所在服务器的传输状态更新。</summary>
    /// <param name="anchor">键盘打开时的定位控件，鼠标右键传空。</param>
    internal void ShowQueueMenu(FrameworkElement? anchor)
    {
        if (QueueMenu.IsOpen || LocalList.SelectedItem is not TransferRowViewModel row)
            return;
        QueueMenu.DataContext = Browser;
        QueueActions.DataContext = row;
        // 展开期间任务可能结束。保留菜单项原位，仅让失效操作变灰，避免鼠标下的命令突然变成另一项。
        PauseItem.Visibility = row.CanPause ? Visibility.Visible : Visibility.Collapsed;
        ResumeItem.Visibility = row.Paused ? Visibility.Visible : Visibility.Collapsed;
        SendNow.Visibility = row.CanSend ? Visibility.Visible : Visibility.Collapsed;
        menus.Show(QueueMenu, anchor ?? PanelMenu.Selection(LocalList), anchor == null);
    }

    /// <summary>处理队列删除键和键盘菜单键，仅移除本地任务。</summary>
    /// <param name="sender">队列列表。</param>
    /// <param name="e">按键信息。</param>
    async void QueueKey(object sender, KeyEventArgs e)
    {
        if (menus.IsOpen)
            return;
        if (e.Key == Key.Enter && Keyboard.FocusedElement is not Ui.Button && Browser is { } browser &&
            LocalList.SelectedItem is TransferRowViewModel selected)
        {
            e.Handled = true;
            await browser.LocateUploadAsync(selected);
            return;
        }
        if (e.Key == Key.Apps || e.Key == Key.F10 && Keyboard.Modifiers == ModifierKeys.Shift)
        {
            e.Handled = true;
            if (!e.IsRepeat)
                ShowQueueMenu(PanelMenu.Selection(LocalList));
            return;
        }
        if (e.Key == Key.Delete && LocalList.SelectedItem is TransferRowViewModel row)
            Browser?.RemoveCommand.Execute(row);
        e.Handled = e.Key == Key.Delete;
    }

    /// <summary>行按钮与右键菜单都传递实际点击的队列项，独立于当前选中行。</summary>
    /// <param name="sender">队列行或菜单中的操作按钮。</param>
    /// <param name="e">点击事件。</param>
    async void QueueItemAction(object sender, RoutedEventArgs e)
    {
        QueueMenu.IsOpen = false;
        if (sender is FrameworkElement { Tag: string action, DataContext: TransferRowViewModel row } &&
            Browser is { } browser)
            await browser.QueueActionAsync(row, action);
    }

    /// <summary>只重试点击的队列项。</summary>
    /// <param name="sender">重试按钮。</param>
    /// <param name="e">按钮事件。</param>
    async void Retry(object sender, RoutedEventArgs e)
    {
        if (Browser is { } browser && sender is FrameworkElement { DataContext: TransferRowViewModel row })
            await browser.RetryAsync(row);
    }

    /// <summary>回车进入路径，退出键还原当前目录。</summary>
    /// <param name="sender">地址栏。</param>
    /// <param name="e">按键信息。</param>
    void EnterPath(object sender, KeyEventArgs e)
    {
        if (Browser is not { } browser)
            return;
        if (e.Key == Key.Escape)
            browser.Address = browser.CurrentPath;
        if (e.Key == Key.Enter)
            browser.BrowseCommand.Execute("go");
        e.Handled = e.Key is Key.Enter or Key.Escape;
    }

    /// <summary>显示或关闭目录筛选，恢复路径输入。</summary>
    /// <param name="sender">搜索按钮或快捷键来源。</param>
    /// <param name="e">交互事件。</param>
    void ToggleSearch(object sender, RoutedEventArgs e)
    {
        if (Browser is not { } browser)
            return;
        if (FilterBox.IsVisible)
        {
            browser.Query = "";
            FilterBox.Visibility = Visibility.Collapsed;
            PathBox.Visibility = GoButton.Visibility = Visibility.Visible;
            RemoteList.Focus();
        }
        else
        {
            browser.Address = browser.CurrentPath;
            PathBox.Visibility = GoButton.Visibility = Visibility.Collapsed;
            FilterBox.Visibility = Visibility.Visible;
            FilterBox.Focus();
        }
    }

    /// <summary>退出筛选并清除查询。</summary>
    /// <param name="sender">输入框。</param>
    /// <param name="e">按键信息。</param>
    void EscapeSearch(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            ToggleSearch(sender, e);
            e.Handled = true;
        }
    }

    /// <summary>刷新、搜索和创建文件夹快捷键。</summary>
    /// <param name="sender">文件视图。</param>
    /// <param name="e">按键信息。</param>
    void PanelKey(object sender, KeyEventArgs e)
    {
        if (menus.IsOpen)
            return;
        if (e.Key == Key.F5)
            Browser?.BrowseCommand.Execute("refresh");
        else if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.F)
            ToggleSearch(sender, e);
        else if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.N)
            Browser?.ActionCommand.Execute("new");
        else
            return;
        e.Handled = true;
    }

    /// <summary>列表内的键盘操作不影响文本框的编辑快捷键。</summary>
    /// <param name="sender">远端列表。</param>
    /// <param name="e">按键信息。</param>
    void RowKey(object sender, KeyEventArgs e)
    {
        if (menus.IsOpen || Keyboard.FocusedElement is Ui.Button)
            return;
        switch (e.Key)
        {
            case Key.F2: Browser?.ActionCommand.Execute("rename"); break;
            case Key.Delete: Browser?.ActionCommand.Execute("delete"); break;
            case Key.Back: Browser?.BrowseCommand.Execute("up"); break;
            case Key.Enter: Browser?.BrowseCommand.Execute("open"); break;
            case Key.Apps:
            case Key.F10 when Keyboard.Modifiers == ModifierKeys.Shift:
                if (!e.IsRepeat)
                    ShowMenu(PanelMenu.Selection(RemoteList), Browser?.Selected);
                break;
            case Key.Escape: RemoteList.SelectedItem = null; break;
            default: return;
        }
        e.Handled = true;
    }

    /// <summary>只响应双击列表条目本身，忽略按钮和滚动条。</summary>
    /// <param name="sender">远端列表。</param>
    /// <param name="e">鼠标事件。</param>
    void EnterFolder(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left || e.OriginalSource is not DependencyObject source ||
            ItemsControl.ContainerFromElement(RemoteList, source) is not ListViewItem { Content: RemoteEntry entry } item ||
            !entry.IsDirectory || entry.IsLink)
            return;
        if (!FromButton(source, item))
            Browser?.BrowseCommand.Execute(entry.Path);
    }

    /// <summary>右键始终以点击的条目为准，空白处清除选择。</summary>
    /// <param name="sender">远端列表。</param>
    /// <param name="e">鼠标事件。</param>
    void ContextAction(object sender, MouseButtonEventArgs e)
    {
        var row = ItemsControl.ContainerFromElement(RemoteList, (DependencyObject)e.OriginalSource) as ListViewItem;
        ShowMenu(null, row?.Content as RemoteEntry);
        e.Handled = true;
    }

    /// <summary>鼠标或键盘打开当前行菜单。</summary>
    /// <param name="sender">行末按钮。</param>
    /// <param name="e">按钮事件。</param>
    void More(object sender, RoutedEventArgs e)
    {
        var control = (FrameworkElement)sender;
        ShowMenu(control, control.DataContext as RemoteEntry);
    }

    /// <summary>弹窗与列表共享同一数据上下文，保证命令目标正确。</summary>
    /// <param name="anchor">按钮锚点，右键时跟随指针。</param>
    /// <param name="entry">触发右键的条目，空白处为空。</param>
    internal void ShowMenu(FrameworkElement? anchor, RemoteEntry? entry)
    {
        if (EntryMenu.IsOpen || Browser == null)
            return;
        Browser.MenuEntry = entry;
        EntryMenu.DataContext = Browser;
        DownloadItem.Visibility = entry is { IsDirectory: false, IsLink: false } ? Visibility.Visible : Visibility.Collapsed;
        menus.Show(EntryMenu, anchor ?? RemoteList, anchor == null);
    }

    /// <summary>执行菜单命令时先关闭菜单。</summary>
    /// <param name="sender">菜单操作按钮。</param>
    /// <param name="e">点击事件。</param>
    void CloseMenu(object sender, RoutedEventArgs e) => EntryMenu.IsOpen = false;
}
