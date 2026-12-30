using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace Snet.Deploy;

/// <summary>预览模式下的真实 WPF 命令库交互，不读写本地库。</summary>
internal static class QuickPreviewChecks
{
    /// <summary>通过工具栏及行尾按钮切换两个菜单，核实不会误选、重复弹出或执行命令。</summary>
    /// <param name="pane">已展开的快捷命令面板。</param>
    /// <param name="model">内存命令库。</param>
    /// <param name="row">首个真实命令行。</param>
    /// <returns>两种菜单显示、互斥及关闭验证任务。</returns>
    static async Task CheckMenusAsync(QuickPanel pane, QuickPanelViewModel model, QuickItem row)
    {
        var click = System.Windows.Controls.Primitives.ButtonBase.ClickEvent;
        pane.LibraryButton.RaiseEvent(new RoutedEventArgs(click));
        await MenuPreviewChecks.PopupAsync(pane.LibraryMenu);
        var actions = PreviewChecks.Descendants(pane.LibraryMenu.Child).OfType<Ui.Button>();
        if (pane.LibraryMenu.Placement != PlacementMode.Bottom || pane.LibraryMenu.PlacementTarget != pane.LibraryButton ||
            !actions.Select(button => button.CommandParameter).SequenceEqual(["import", "export", "restore"]))
            throw new InvalidOperationException("Unexpected quick command library actions");
        var more = PreviewChecks.Descendants(pane.Items).OfType<Ui.Button>()
            .Single(button => ReferenceEquals(button.DataContext, row) && button.IsVisible);
        more.RaiseEvent(new RoutedEventArgs(click));
        await MenuPreviewChecks.PopupAsync(pane.ItemMenu);
        more.RaiseEvent(new RoutedEventArgs(click));
        await MenuPreviewChecks.PopupAsync(pane.ItemMenu);
        if (pane.LibraryMenu.IsOpen || pane.ItemMenu.PlacementTarget != more || pane.ItemMenu.Placement != PlacementMode.Bottom ||
            !ReferenceEquals(model.Selected, row.Command) || !ReferenceEquals(pane.Items.SelectedItem, row) ||
            !PreviewChecks.Descendants(pane.ItemMenu.Child).OfType<Ui.Button>().Any(button => Equals(button.CommandParameter, "edit") && button.IsVisible))
            throw new InvalidOperationException("Quick command menu lost its target or actions");
        Press(pane.ItemMenu.Child, Key.Escape);
        await MenuPreviewChecks.PopupAsync(pane.ItemMenu, false);
        Press(pane.Items, Key.Apps);
        await MenuPreviewChecks.PopupAsync(pane.ItemMenu);
        if (pane.ItemMenu.Placement != PlacementMode.Bottom ||
            pane.ItemMenu.PlacementTarget != pane.Items.ItemContainerGenerator.ContainerFromItem(row))
            throw new InvalidOperationException("Keyboard shortcut menu did not follow the selected command row");
        Press(pane.ItemMenu.Child, Key.Escape);
        await MenuPreviewChecks.PopupAsync(pane.ItemMenu, false);
    }

    /// <summary>从发起菜单的列表或弹层派发键盘事件并确认没有穿透。</summary>
    /// <param name="element">当前按键来源。</param>
    /// <param name="key">菜单键或退出键。</param>
    static void Press(UIElement element, Key key)
    {
        var args = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(element), Environment.TickCount, key)
            { RoutedEvent = Keyboard.PreviewKeyDownEvent };
        element.RaiseEvent(args);
        if (!args.Handled)
            throw new InvalidOperationException($"Unhandled command menu key: {key}");
    }

    /// <summary>检查侧栏、分组、筛选、模板与编辑器，并恢复原始终端布局。</summary>
    /// <param name="window">离线工作台。</param>
    /// <param name="panel">实际命令台面板。</param>
    /// <param name="shell">模拟终端。</param>
    /// <param name="small">是否为最小窗口。</param>
    /// <returns>全部检查通过的任务。</returns>
    internal static async Task RunAsync(MainWindow window, TerminalPanel panel, TerminalViewModel shell, bool small)
    {
        if (panel.QuickPane.DataContext is not QuickPanelViewModel quick || panel.QuickPane.IsVisible)
            throw new InvalidOperationException("Unexpected initial quick command state");
        CheckSpacing(panel);
        panel.QuickButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        await Task.Delay(120);
        window.UpdateLayout();
        if (!panel.QuickPane.IsVisible || panel.QuickPane.Items.Items.Count < 30 || panel.TerminalInput.ActualWidth < 90 ||
            panel.QuickPane.ActualWidth > panel.ActualWidth - 275 || !panel.ClearButton.IsVisible)
            throw new InvalidOperationException($"Quick command panel {panel.QuickPane.ActualWidth} / input {panel.TerminalInput.ActualWidth} / {panel.QuickPane.Items.Items.Count}");
        CheckSpacing(panel);
        double width = panel.QuickPane.Width;
        panel.QuickPane.Width = panel.QuickPane.MinWidth;
        window.UpdateLayout();
        CheckSpacing(panel);
        panel.QuickPane.Width = width;
        window.UpdateLayout();
        CheckSpacing(panel);
        PreviewChecks.Capture(window, small ? "quick-commands-small.png" : "quick-commands.png");
        var first = quick.Rows.First(row => row.Command != null);
        await CheckMenusAsync(panel.QuickPane, quick, first);
        await quick.ActionCommand.ExecuteAsync("favorite");
        await quick.ActionCommand.ExecuteAsync("favorites");
        if (quick.Rows.Count(row => row.Command?.Favorite == true) != 1)
            throw new InvalidOperationException("Quick favorite filter did not update");
        await quick.ActionCommand.ExecuteAsync("favorite");
        await quick.ActionCommand.ExecuteAsync("all");
        var beforeCollapse = quick.Rows.Count;
        await quick.UseAsync(quick.Rows[0], false);
        if (quick.Rows.Count >= beforeCollapse)
            throw new InvalidOperationException("Folder was not collapsed");
        quick.Query = first.Group;
        if (!quick.Rows.Contains(first))
            throw new InvalidOperationException("Search must reveal a command inside a collapsed folder");
        quick.Query = "";
        quick.Relocalize();
        if (!quick.Rows[0].Collapsed || quick.Rows.Contains(first) || !await quick.FlushAsync())
            throw new InvalidOperationException("Search or relocalization lost the collapsed folder");
        await quick.UseAsync(quick.Rows[0], false);
        quick.Query = "ServiceUnit";
        var command = quick.Rows.First(row => row.Command?.IsTrustedReadOnly == true);
        shell.Input = "echo draft";
        if (await quick.UseAsync(command, true) || shell.Input != "echo draft")
            throw new InvalidOperationException("Quick command replaced a manual draft");
        shell.Input = "";
        string before = shell.Output;
        if (!await quick.UseAsync(command, false) || !shell.Input.Contains(shell.Server.Unit) || before != shell.Output)
            throw new InvalidOperationException("Quick command should prepare the current package without sending");
        var write = quick.Rows.First(row => row.Command?.RequiresAdmin == true);
        if (!await quick.UseAsync(write, true) || before != shell.Output || !shell.Input.Contains("systemctl"))
            throw new InvalidOperationException("Service change was not left for explicit confirmation");
        shell.Input = "";
        if (!await quick.UseAsync(command, true) || before == shell.Output || shell.Input.Length != 0)
            throw new InvalidOperationException("Trusted built-in did not reach preview terminal");
        quick.Query = "";
        await quick.ActionCommand.ExecuteAsync("recent");
        if (quick.Rows.Count != 2)
            throw new InvalidOperationException("Recent commands must be unique");
        await quick.ActionCommand.ExecuteAsync("all");
        if (!small)
        {
            var custom = command.Command! with { Id = Guid.NewGuid(), Favorite = true, RequiresConfirmation = true };
            var model = new QuickEditorViewModel(custom, [], shell.Server, "Monitor");
            var dialog = new QuickDialog(window, model);
            try
            {
                dialog.Show();
                await Task.Delay(120);
                if (!dialog.CommandInput.IsVisible || dialog.CommandInput.Text != custom.Command || !model.Preview.Contains(shell.Server.Unit))
                    throw new InvalidOperationException("Quick editor template binding");
                PreviewChecks.Capture(dialog, "quick-editor.png");
            }
            finally { dialog.Close(); }
            var review = new QuickDialog(window, new QuickEditorViewModel([custom]));
            try
            {
                review.Show();
                await Task.Delay(100);
                if (review.CommandInput.IsVisible)
                    throw new InvalidOperationException("Import review must not show command actions");
                PreviewChecks.Capture(review, "quick-import.png");
            }
            finally { review.Close(); }
        }
        panel.QuickButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        window.UpdateLayout();
        if (panel.QuickPane.IsVisible || panel.PromptMargin != new Thickness())
            throw new InvalidOperationException("Quick command layout did not restore");
        CheckSpacing(panel);
    }

    /// <summary>按实际布局检查输出框、发送按钮和侧栏。展开时将拖动条计入分隔线左侧留白。</summary>
    /// <param name="panel">已完成布局的离线终端。</param>
    static void CheckSpacing(TerminalPanel panel)
    {
        Rect Bounds(FrameworkElement element) => new(element.TranslatePoint(new Point(), panel), element.RenderSize);
        static bool Inset(double gap) => Math.Abs(gap - 8) <= 1;

        var pane = panel.QuickPane;
        var output = Bounds(panel.OutputFrame);
        var send = Bounds(panel.SendButton);
        double edge = pane.IsVisible ? Bounds(pane.PaneFrame).Left : panel.ActualWidth;
        if (!Inset(output.Left) || !Inset(output.Top - Bounds(panel.TerminalBar).Bottom) || !Inset(edge - output.Right) ||
            !Inset(edge - send.Right) || !Inset(send.Top - output.Bottom) || !Inset(panel.ActualHeight - send.Bottom) ||
            panel.QuickSplitter.IsVisible != pane.IsVisible)
            throw new InvalidOperationException($"Terminal spacing: output {output}, send {send}, right edge {edge}");
        if (!pane.IsVisible)
            return;
        var search = Bounds(pane.QuickSearch);
        if (!Inset(search.Left - edge - pane.PaneFrame.BorderThickness.Left) || !Inset(search.Top - Bounds(pane.QuickBar).Bottom) ||
            !Inset(panel.ActualWidth - Bounds(pane.RecentButton).Right) || panel.QuickSplitter.ActualWidth < 3)
            throw new InvalidOperationException($"Quick panel spacing: search {search}, pane {Bounds(pane.PaneFrame)}, splitter {panel.QuickSplitter.ActualWidth}");
    }
}
