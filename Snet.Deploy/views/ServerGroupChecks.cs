using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace Snet.Deploy;

/// <summary>在离线工作台中检查分组切换、收起、选择、计数与标签过滤。</summary>
internal static class ServerGroupChecks
{
    /// <summary>使用当前演示服务器构造多级分组，完成后恢复原有列表。</summary>
    /// <param name="window">当前演示主窗口。</param>
    /// <param name="model">离线工作台模型。</param>
    /// <returns>真实 WPF 控件完成绑定与渲染的任务。</returns>
    internal static async Task RunAsync(MainWindow window, MainWindowModel model)
    {
        var pane = PreviewChecks.Descendants(window).OfType<Workbench>().Single().ServerPane;
        var current = model.Current!;
        var initial = model.Rows.Select(row => (row.Server, row.Server.GroupPath, row.Server.Tags)).ToArray();
        var label = Translate("生产线", "Line");
        var nested = label + "/" + Translate("采集", "Capture");
        try
        {
            initial[0].Server.GroupPath = nested;
            initial[1].Server.GroupPath = nested;
            initial[0].Server.Tags = ["Primary"];
            pane.ToggleGroups.Command.Execute(null);
            await Dispatcher.Yield(DispatcherPriority.ContextIdle);
            var groups = model.ServerEntries.OfType<ServerGroupNode>().ToList();
            var node = groups.Single(group => group.Location.Path == nested);
            if (!model.TreeMode || !ReferenceEquals(model.Current, current) || !ReferenceEquals(pane.Servers.SelectedItem, model.SelectedRow)
                || groups.Count(group => group.Parent == null) != 2 || !groups.Any(group => group.Location.Path == "/")
                || !node.CountText.Contains("2 / 2") || !PreviewChecks.Descendants(pane).OfType<Ui.Button>().Any(button => button.Name == "ExpandGroup"))
                throw new InvalidOperationException("Missing server groups, selection or online count");
            pane.Servers.ScrollIntoView(model.SelectedRow);
            await Dispatcher.Yield(DispatcherPriority.ContextIdle);
            if (pane.Servers.ItemContainerGenerator.ContainerFromItem(model.SelectedRow) is not System.Windows.Controls.ListViewItem { IsSelected: true } selected ||
                !PreviewChecks.Descendants(selected).OfType<System.Windows.Controls.Border>().Any(marker => marker.Name == "ServerSelection" && marker.IsVisible))
                throw new InvalidOperationException("Missing selected group row marker");
            PreviewChecks.Capture(window, "server-groups.png");
            await CheckMenuAsync(window, pane, groups.First(group => group.Parent == null), "project", true);
            await CheckMenuAsync(window, pane, groups.First(group => group.Location.Path == "/"), "ungrouped", true);
            await CheckMenuAsync(window, pane, node, "group", false);
            if (!ReferenceEquals(current, model.Current) || !ReferenceEquals(pane.Servers.SelectedItem, model.SelectedRow))
                throw new InvalidOperationException("Opening a tree menu changed the server selection");
            var header = (ListViewItem)pane.Servers.ItemContainerGenerator.ContainerFromItem(node);
            var toggle = PreviewChecks.Descendants(header).OfType<Ui.Button>().Single(button => button.Name == "ExpandGroup");
            var peer = new System.Windows.Automation.Peers.ButtonAutomationPeer(toggle);
            ((System.Windows.Automation.Provider.IInvokeProvider)peer).Invoke();
            await Dispatcher.Yield(DispatcherPriority.ContextIdle);
            if (model.ServerEntries.Contains(node.Members.First()) || model.SelectActionRow(node.Members[1]) || !ReferenceEquals(model.Current, current))
                throw new InvalidOperationException("Collapsed group changed active SSH session");
            if (window.IsActive && (Keyboard.FocusedElement as FrameworkElement)?.DataContext != node)
                throw new InvalidOperationException("Folding a group lost its keyboard focus");
            model.Query = "#primary";
            await Dispatcher.Yield(DispatcherPriority.ContextIdle);
            if (model.Rows.Count != 1 || !model.ServerEntries.Contains(model.Rows[0]) || !ReferenceEquals(model.Current, initial[0].Server))
                throw new InvalidOperationException("Tag search failed to reveal a collapsed result");
            model.Query = "";
            node = model.ServerEntries.OfType<ServerGroupNode>().Single(group => group.Location.Path == nested);
            if (node.Expanded)
                throw new InvalidOperationException("Tag search overwrote expansion preference");
            node.ToggleCommand.Execute(null);
            await Dispatcher.Yield(DispatcherPriority.ContextIdle);
            var other = node.Members[1];
            pane.Servers.SelectedItem = other;
            if (!ReferenceEquals(model.Current, other.Server) || model.ActiveChoice?.Package.Id != other.Server.ActivePackageId)
                throw new InvalidOperationException("Group row selection lost package linkage");
            var before = node.CountText;
            bool verified = other.Server.SshVerified;
            other.Server.SshVerified = false;
            other.Update();
            bool adjusted = node.CountText != before;
            other.Server.SshVerified = verified;
            other.Update();
            if (!adjusted || node.CountText != before)
                throw new InvalidOperationException("Group online counts drifted");
            node.EditCommand.Execute(null);
            await Dispatcher.Yield(DispatcherPriority.ContextIdle);
            if (!pane.GroupPathInput.IsVisible || model.GroupInput != nested)
                throw new InvalidOperationException("Group name and path editor not visible");
            model.CancelGroupCommand.Execute(null);
        }
        finally
        {
            foreach (var (server, path, tags) in initial)
            {
                server.GroupPath = path;
                server.Tags = tags;
            }
            model.Query = "";
            if (model.TreeMode)
                model.ToggleGroupsCommand.Execute(null);
            model.SelectedRow = model.Rows.Single(row => ReferenceEquals(row.Server, current));
            await Dispatcher.Yield(DispatcherPriority.ContextIdle);
        }
        if (!ReferenceEquals(pane.Servers.SelectedItem, model.SelectedRow) || pane.Servers.Items.Count != initial.Length)
            throw new InvalidOperationException("Returning to the paged server list lost selection");
    }

    /// <summary>对真实模板派发按键，检查焦点所在行已处理快捷键。</summary>
    /// <param name="element">标题按钮或名称输入框。</param>
    /// <param name="key">要发送的快捷键。</param>
    static void Press(FrameworkElement element, Key key)
    {
        var args = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(element), Environment.TickCount, key)
            { RoutedEvent = Keyboard.PreviewKeyDownEvent };
        element.RaiseEvent(args);
        if (!args.Handled)
            throw new InvalidOperationException($"Tree did not handle {key}");
    }

    /// <summary>在虚拟化列表中核对三类菜单、图标、标题就地编辑和取消，保持离线只读。</summary>
    /// <param name="window">离线主窗口。</param>
    /// <param name="pane">服务器列表。</param>
    /// <param name="node">待测的真实树节点。</param>
    /// <param name="kind">截图文件中的节点类型。</param>
    /// <param name="rightClick">通过右键或更多按钮打开。</param>
    /// <returns>菜单关闭并恢复原名称后的任务。</returns>
    static async Task CheckMenuAsync(MainWindow window, ServerList pane, ServerGroupNode node, string kind, bool rightClick)
    {
        pane.Servers.ScrollIntoView(node);
        await Dispatcher.Yield(DispatcherPriority.ContextIdle);
        var row = (ListViewItem)pane.Servers.ItemContainerGenerator.ContainerFromItem(node);
        var controls = PreviewChecks.Descendants(row).OfType<Ui.Button>().ToArray();
        var title = controls.Single(item => item.Name == "ExpandGroup");
        var more = controls.Single(item => item.Name == "GroupMore");
        var surface = PreviewChecks.Descendants(row).OfType<Grid>().Single(item => item.Name == "GroupRow");
        if (more.IsVisible != surface.IsMouseOver || more.ActualWidth <= 0)
            throw new InvalidOperationException("Tree menu button should reserve space and appear only on hover");
        title.Focus();
        if (rightClick)
            title.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Right)
                { RoutedEvent = Mouse.PreviewMouseUpEvent });
        else
            more.Command.Execute(more.CommandParameter);
        var flyout = PreviewChecks.Descendants(row).OfType<Ui.Flyout>().Single();
        var popup = await MenuPreviewChecks.FlyoutAsync(flyout);
        if (!node.MenuOpen || !flyout.IsOpen || !more.IsVisible || flyout.Content is not FrameworkElement { IsVisible: true } menu)
            throw new InvalidOperationException($"Tree flyout not visible: {kind}, model={node.MenuOpen}, popup={flyout.IsOpen}, more={more.IsVisible}, actions={node.Actions.Count}");
        var actions = PreviewChecks.Descendants(menu).OfType<Ui.Button>().Where(item => item.IsVisible).ToArray();
        var labels = actions.Select(action => (MenuAction)action.DataContext).ToArray();
        more.Command.Execute(more.CommandParameter);
        await Dispatcher.Yield(DispatcherPriority.ContextIdle);
        if (!node.MenuOpen || !popup.IsOpen || !actions.All(action => action.IsVisible) ||
            !labels.SequenceEqual(node.Actions, ReferenceEqualityComparer.Instance))
            throw new InvalidOperationException($"Repeated menu request replaced the open group actions: {kind}");
        PreviewChecks.Capture((FrameworkElement)popup.Child, $"tree-{kind}-menu.png");
        if (actions.Length != (kind == "ungrouped" ? 3 : 6) ||
            labels.Any(item => item.Glyph == "ContentCopy") != (kind == "project") ||
            labels.Any(item => item.Glyph == "FolderMoveOutline") != (kind == "group") ||
            labels.Any(item => item.Glyph == "DeleteOutline") != (kind != "ungrouped") ||
            actions.Any(item => item.Command == null || !item.IsEnabled || !PreviewChecks.Descendants(item).OfType<MaterialDesignThemes.Wpf.PackIcon>().Any()))
            throw new InvalidOperationException($"Incorrect group actions: {kind}, count {actions.Length}, " +
                string.Join(", ", labels.Select(item => item.Glyph)));
        var rename = labels.Single(item => item.Title == node.RenameTitle);
        await rename.Command.ExecuteAsync(null);
        await MenuPreviewChecks.FlyoutAsync(flyout, false);
        var input = PreviewChecks.Descendants(row).OfType<TextBox>().Single(item => item.Name == "RenameInput");
        if (node.MenuOpen || !node.IsRenaming || !input.IsVisible || input.SelectedText != node.Title ||
            window.IsActive && !input.IsKeyboardFocusWithin || pane.GroupPathInput.IsVisible)
            throw new InvalidOperationException($"Rename did not select the original title: {kind} / {input.SelectedText} / {input.IsKeyboardFocusWithin}");
        if (kind == "project")
            PreviewChecks.Capture(window, "tree-rename.png");
        input.Text = "Draft";
        Press(input, Key.Escape);
        await Dispatcher.Yield(DispatcherPriority.ContextIdle);
        if (node.IsRenaming || input.IsVisible || !title.IsVisible || node.Title == "Draft")
            throw new InvalidOperationException("Escape committed an unfinished name");
        if (window.IsActive && !surface.IsKeyboardFocusWithin)
            throw new InvalidOperationException("Escape did not return focus to the group");
        if (kind == "project")
        {
            Press(title, Key.Apps);
            await MenuPreviewChecks.FlyoutAsync(flyout);
            // 模拟另一控件接管输入。应同步收起、释放原行，随后允许用户正常再开。
            try
            {
                if (!window.CaptureMouse())
                    throw new InvalidOperationException("Could not transfer tree menu capture");
            }
            finally { window.ReleaseMouseCapture(); }
            await MenuPreviewChecks.FlyoutAsync(flyout, false);
            if (node.MenuOpen)
                throw new InvalidOperationException("Tree menu retained a stale open state after losing capture");
            Press(title, Key.Apps);
            await MenuPreviewChecks.FlyoutAsync(flyout);
            if (!node.MenuOpen || !menu.IsVisible || window.IsActive && !menu.IsKeyboardFocusWithin)
                throw new InvalidOperationException("Keyboard menu did not open with focus");
            Press(menu, Key.Escape);
            await MenuPreviewChecks.FlyoutAsync(flyout, false);
            if (node.MenuOpen || menu.IsVisible)
                throw new InvalidOperationException("Keyboard menu did not close");
        }
        Press(title, Key.F2);
        await Dispatcher.Yield(DispatcherPriority.ContextIdle);
        if (!node.IsRenaming || input.SelectedText != node.Title)
            throw new InvalidOperationException("F2 did not reopen the correct name");
        Press(input, Key.Enter);
        if (!node.IsRenaming)
            throw new InvalidOperationException("Preview permitted writing a group");
        Press(input, Key.Escape);
    }
}
