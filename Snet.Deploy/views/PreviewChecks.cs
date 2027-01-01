using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Snet.Windows.Core.handler;
using Snet.Windows.Core.@enum;
using Snet.Windows.Controls.property;
using Snet.Windows.Controls.property.wpf;

namespace Snet.Deploy;

/// <summary>只在显式离线演示模式下执行的 WPF 交互回归。</summary>
internal static class PreviewChecks
{
    /// <summary>通过真实窗口切换发布记录，验证只读差异列表及续发按钮状态。</summary>
    /// <param name="owner">离线工作台。</param>
    /// <returns>验证并关闭两个窗口的任务。</returns>
    static async Task CheckReleaseBoardAsync(MainWindow owner)
    {
        var host = new Target { Name = "Monitor 01", Host = "192.0.2.11", Service = "snet-monitor" };
        var task = ReleaseTask.Create(host, PackageProfile.From(host, "Monitor", Guid.NewGuid()));
        var done = task with { Stage = ReleaseStep.Completed };
        var pending = task with { PackageId = Guid.NewGuid(), Package = "Gateway · snet-gateway.service", Stage = ReleaseStep.Applying };
        var now = DateTimeOffset.UtcNow;
        var history = new ReleaseBoardModel([
            new(Guid.NewGuid(), now, DeploymentMode.Auto, [done, pending]),
            new(Guid.NewGuid(), now.AddMinutes(-10), DeploymentMode.Full, [done])], false, false);
        var diff = new ReleaseBoardModel("Monitor", new DeploymentDiff([
            new("Monitor.dll", DeploymentDiffKind.Changed, 10240),
            new("Gateway.dll", DeploymentDiffKind.Added, 24024),
            new("models/test.bin", DeploymentDiffKind.Unchanged, 2097152),
            new("config/site.ini", DeploymentDiffKind.Preserved, 384),
            new("Old.dll", DeploymentDiffKind.Obsolete, 2048)], 2112000, 14800));
        foreach (var data in new[] { history, diff })
        {
            var board = new ReleaseBoard(data) { Owner = owner };
            try
            {
                board.Show();
                await Task.Delay(140);
                board.UpdateLayout();
                if (board.RunList.IsVisible != data.History || board.ContinueButton.IsVisible != data.History ||
                    board.Details.Items.Count != (data.History ? 2 : 5) || !board.Details.IsVisible ||
                    board.ContinueButton.IsEnabled != data.History || !Descendants(board.Details).OfType<TextBlockEx>()
                        .Any(label => label.Text == (data.History ? pending.Package : "config/site.ini")))
                    throw new InvalidOperationException("Release board template or selection");
                Capture(board, data.History ? "release-history.png" : "release-files.png");
                if (!data.History)
                {
                    board.ChangesOnly.IsChecked = true;
                    board.UpdateLayout();
                    if (board.Details.Items.Count != 4 || board.Details.Items.OfType<DeploymentDiffFile>().Any(f => f.Kind == DeploymentDiffKind.Unchanged))
                        throw new InvalidOperationException("Unchanged file filter");
                    continue;
                }
                board.RunList.SelectedIndex = 1;
                board.UpdateLayout();
                if (board.ContinueButton.IsEnabled || board.Details.Items.Count != 1)
                    throw new InvalidOperationException("Completed release can be resumed");
            }
            finally { board.Close(); }
        }
    }

    /// <summary>用真实页签检查磁盘分组、右键详情、未挂载保护及跨分区导航。演示不得碰触 SSH。</summary>
    /// <param name="window">离线窗口。</param>
    /// <param name="view">磁盘工作区。</param>
    /// <param name="files">当前服务器的浏览模型。</param>
    /// <param name="small">是否正在检查最小窗口。</param>
    /// <returns>恢复原目录、上传目标和侧栏后的任务。</returns>
    static async Task CheckDiskNavigationAsync(MainWindow window, FilesPanel view, FileBrowserViewModel files, bool small)
    {
        await files.BrowseAsync("disks");
        var original = files.CurrentPath;
        var selection = files.TargetPath;
        var first = files.Queue[0];
        var data = files.DiskRows.Single(row => row.Mounted && row.Label == "/data");
        var archive = files.DiskRows.Single(row => row.Mounted && row.Label == "/archive");
        var spare = files.DiskRows.Single(row => row.Mountable);
        view.UpdateLayout();
        if (data.Drive != archive.Drive || data.Kind != "HDD" || files.DiskRows.Count(row => row.IsDrive) != 3 ||
            !view.DiskList.IsVisible || view.SideList.IsVisible || DiskNode.Resolve(files.DiskRows, "/data2")?.Label != "/" ||
            DiskNode.Resolve(files.DiskRows, "/data/logs") != data || !view.ShortcutBar.IsVisible)
            throw new InvalidOperationException("Disk inventory, grouping or mount path selection");
        view.DiskList.ScrollIntoView(data);
        await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ContextIdle);
        var button = Descendants(view.DiskList).OfType<Ui.Button>().Single(control => control.CommandParameter == data);
        button.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Right)
            { RoutedEvent = UIElement.PreviewMouseRightButtonUpEvent });
        view.UpdateLayout();
        if (files.Detail != data || !view.DiskInspector.IsVisible || files.TargetPath != selection ||
            files.CurrentPath != original || files.Queue[0] != first || view.DiskInspector.ActualHeight < 135)
            throw new InvalidOperationException($"Disk inspection changed the upload destination or clipped details: {view.DiskInspector.RenderSize}");
        await files.SelectDiskCommand.ExecuteAsync(data);
        view.UpdateLayout();
        if (files.TargetPath != "/data" || files.Detail != data || !data.Active || files.FreeText.Length == 0)
            throw new InvalidOperationException("Mounted volume did not update the file destination");
        await Task.Delay(150);
        var scroll = view.DiskInspector.DetailsScroll;
        if (!small && scroll.ScrollableHeight > 1)
            throw new InvalidOperationException($"Disk details need {scroll.ScrollableHeight} more pixels at {window.RenderSize}, viewport {scroll.ViewportHeight}");
        if (small && scroll.ScrollableHeight > 1)
        {
            scroll.ScrollToEnd();
            await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ContextIdle);
            if (scroll.ScrollableHeight - scroll.VerticalOffset > 1)
                throw new InvalidOperationException("Cannot reach the bottom of disk details in the compact window");
            scroll.ScrollToTop();
            await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ContextIdle);
        }
        Capture(window, small ? "disk-detail-small.png" : "disk-detail.png");
        await files.SelectDiskCommand.ExecuteAsync(spare);
        view.UpdateLayout();
        if (files.TargetPath != "/data" || !view.DiskInspector.Mount.IsVisible || files.WritableMount ||
            files.Detail != spare || spare.HasUsage)
            throw new InvalidOperationException("Unmounted volume changed the target or selected writes");
        var inspector = view.DiskInspector;
        var bar = inspector.MountBar;
        var origin = bar.TranslatePoint(new Point(), inspector);
        var buttonCenter = inspector.Mount.TranslatePoint(new Point(0, inspector.Mount.ActualHeight / 2), bar);
        if (bar.BorderThickness != new Thickness(0, 1, 0, 0) || Math.Abs(origin.X - 1) > 1 ||
            Math.Abs(origin.X + bar.ActualWidth - inspector.ActualWidth) > 1 ||
            Math.Abs(origin.Y + bar.ActualHeight - inspector.ActualHeight) > 1 ||
            Math.Abs(buttonCenter.Y - (bar.ActualHeight + 1) / 2) > 1)
            throw new InvalidOperationException($"Mount bar alignment {origin}, {bar.RenderSize}, button {buttonCenter}");
        if (!small)
        {
            view.DiskInspector.DetailsScroll.ScrollToBottom();
            await Task.Delay(150);
            Capture(window, "disk-unmounted.png");

            var rows = files.DiskRows;
            files.WritableMount = true;
            files.MarkDiskStale(false);
            try
            {
                view.DiskList.ScrollIntoView(spare);
                await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ContextIdle);
                if (!view.DiskNotice.IsVisible || view.DiskNotice.Text.Length == 0 || !inspector.StaleNotice.IsVisible ||
                    inspector.Mount.IsEnabled || bar.IsEnabled || files.WritableMount || files.DiskRows != rows ||
                    files.Detail != spare || files.TargetDisk != null || files.TargetPath != "/data" ||
                    view.DiskNotice.TranslatePoint(new Point(0, view.DiskNotice.ActualHeight), view.DiskList).Y > 0)
                    throw new InvalidOperationException("Stale inventory lost its rows, overlapped content or exposed mount actions");
                Capture(window, "disk-stale.png");
            }
            finally
            {
                await files.DiskCommand.ExecuteAsync("refresh");
                await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ContextIdle);
            }
            if (view.DiskNotice.IsVisible || inspector.StaleNotice.IsVisible || !inspector.Mount.IsEnabled ||
                files.WritableMount || !spare.SameDevice(files.Detail) || files.TargetPath != "/data")
                throw new InvalidOperationException("Disk refresh did not restore the live view safely");
        }
        await files.DiskCommand.ExecuteAsync("mount");
        if (files.Message.Length == 0 || files.TargetPath != "/data")
            throw new InvalidOperationException("Offline preview attempted a mount");
        files.WritableMount = true;
        await files.DiskCommand.ExecuteAsync("refresh");
        if (!files.WritableMount || !spare.SameDevice(files.Detail) || files.TargetPath != "/data")
            throw new InvalidOperationException("A read-only disk refresh lost the user's pending choice");
        archive = files.DiskRows.Single(row => row.Mounted && row.Label == "/archive");
        await files.SelectDiskCommand.ExecuteAsync(archive);
        if (files.WritableMount || files.Detail != archive || files.Queue[0] != first || files.TargetPath != "/archive")
            throw new InvalidOperationException("Cross-device navigation retained mount permission or lost transfer");
        await files.DiskCommand.ExecuteAsync("details");
        await files.BrowseAsync(original);
        files.Selected = files.Entries.Single(item => item.Path == selection);
        view.DiskList.ScrollIntoView(files.DiskRows[0]);
        view.RemoteList.ScrollIntoView(files.Selected);
        await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ContextIdle);
        if (files.ShowDetail || files.TargetPath != selection)
            throw new InvalidOperationException("Disk workspace failed to restore original selection");
    }

    /// <summary>遍历已加载的模板以验证真正的输入控件。</summary>
    /// <param name="root">枚举起点。</param>
    /// <returns>模板内按深度优先顺序排列的子元素。</returns>
    internal static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            yield return child;
            foreach (var nested in Descendants(child))
                yield return nested;
        }
    }

    /// <summary>保存实际呈现的窗口内容。</summary>
    /// <param name="window">已完成布局的视图。</param>
    /// <param name="path">截图文件路径。</param>
    internal static void Capture(FrameworkElement window, string path)
    {
        window.UpdateLayout();
        CheckScrollBars(window);
        var bitmap = new RenderTargetBitmap((int)window.ActualWidth, (int)window.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(window);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(path);
        encoder.Save(stream);
    }

    /// <summary>检查实际可滚动区域的横纵滑块，防止退回系统宽轨道或丢失拖动手柄。</summary>
    /// <param name="root">工作台、弹窗或菜单的可视根节点。</param>
    static void CheckScrollBars(FrameworkElement root)
    {
        foreach (var bar in Descendants(root).OfType<System.Windows.Controls.Primitives.ScrollBar>())
        {
            if (!bar.IsVisible || bar.Maximum <= bar.Minimum || bar.ActualWidth < 1 || bar.ActualHeight < 1)
                continue;
            bool vertical = bar.Orientation == System.Windows.Controls.Orientation.Vertical;
            double thickness = vertical ? bar.ActualWidth : bar.ActualHeight;
            if (thickness > 15 || bar.Style == null || !Descendants(bar).OfType<System.Windows.Controls.Primitives.Thumb>().Any())
                throw new InvalidOperationException($"Unexpected {bar.Orientation} scrollbar in {bar.TemplatedParent?.GetType().Name}: {thickness}");
        }
    }


    /// <summary>待模板呈现后保存对话框截图并按取消关闭。</summary>
    /// <param name="owner">打开编辑器的工作台窗口。</param>
    /// <param name="file">截图文件名。</param>
    /// <returns>完成检查、截图和关闭的任务。</returns>
    private static async Task CaptureDialogAsync(Window owner, string file)
    {
        await Task.Delay(400);
        var dialog = owner.OwnedWindows.OfType<WorkspaceDialog>().Single();
        try
        {
            if (file == "add-server.png" && dialog.DataContext is not ServerEditorViewModel)
                throw new InvalidOperationException("Expected the server editor");
            dialog.UpdateLayout();
            if (dialog.DataContext is ImportViewModel review)
            {
                var list = Descendants(dialog).OfType<System.Windows.Controls.ListView>().Single(item => item.Name == "ReviewRows");
                var timer = System.Diagnostics.Stopwatch.StartNew();
                while (list.ItemContainerGenerator.ContainerFromIndex(0) is not FrameworkElement { IsVisible: true, ActualHeight: > 0 }
                    && timer.Elapsed < TimeSpan.FromSeconds(10))
                    await Task.Delay(50);
                if (review.Rows is not [{ Server.Name: "Demo", Allowed: false, Report.Length: > 0 }] || dialog.Accept.IsEnabled ||
                    list.ItemContainerGenerator.ContainerFromIndex(0) is not FrameworkElement { IsVisible: true, ActualHeight: > 0 })
                    throw new InvalidOperationException("Import review must show a disabled row for the invalid demo server");
            }
            CheckDialogEdges(dialog);
            if (dialog.DataContext is PackageEditorViewModel)
                CheckPackageEdges(dialog);
            if (dialog.DataContext is ServerEditorViewModel)
            {
                var view = Descendants(dialog).OfType<ServerEditor>().Single();
                CheckFieldIcons(view.ConnectionPanel, 10);
                var title = Descendants(view.ConnectionPanel).OfType<FrameworkElement>().Single(item => item.Name == "SectionHeader" && item.IsVisible);
                var left = (FrameworkElement)VisualTreeHelper.GetParent(title);
                var right = view.PackagesHeader;
                double offset = left.TranslatePoint(new Point(), right).Y;
                if (Math.Abs(offset) > 0.5 || Math.Abs(left.ActualHeight - right.ActualHeight) > 0.5)
                    throw new InvalidOperationException($"Server headers: offset {offset}, heights {left.ActualHeight}/{right.ActualHeight}");
            }
            CheckSelectionColors(dialog);
            Capture(dialog, file);
            if (file is "add-package.png" or "add-server.png" or "import.png")
            {
                dialog.Width = dialog.MinWidth;
                dialog.Height = dialog.MinHeight;
                await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ContextIdle);
                dialog.UpdateLayout();
                CheckDialogEdges(dialog);
                if (!dialog.Accept.IsVisible || dialog.FooterNote.ActualWidth < 100 ||
                    dialog.FooterNote.TranslatePoint(new Point(dialog.FooterNote.ActualWidth, 0), dialog.CancelButton).X > 0)
                    throw new InvalidOperationException("Narrow dialog footer overlap: " + file);
                if (dialog.DataContext is PackageEditorViewModel)
                    CheckPackageEdges(dialog);
                Capture(dialog, Path.GetFileNameWithoutExtension(file) + "-small.png");
            }
        }
        finally { dialog.Close(); }
    }

    /// <summary>按实际按钮矩形验证标题栏末端留白，包含按钮自身的外边距。</summary>
    /// <param name="group">含右侧操作按钮的分组。</param>
    /// <param name="inset">顶部、右侧和底部的预期留白。</param>
    static void CheckHeaderEdges(System.Windows.Controls.GroupBox group, double inset)
    {
        var header = (FrameworkElement)group.Header;
        var button = Descendants(header).OfType<Ui.Button>().Where(item => item.IsVisible)
            .MaxBy(item => item.TranslatePoint(new Point(item.ActualWidth, 0), group).X)
            ?? throw new InvalidOperationException("Missing header action: " + group.Name);
        var padding = MaterialDesignThemes.Wpf.GroupBoxAssist.GetHeaderPadding(group);
        var origin = button.TranslatePoint(new Point(), group);
        double right = group.ActualWidth - origin.X - button.ActualWidth;
        double bottom = header.ActualHeight + padding.Top + padding.Bottom - origin.Y - button.ActualHeight;
        if (Math.Abs(button.ActualHeight - button.ActualWidth) > 1 || Math.Abs(origin.Y - inset) > 1 ||
            Math.Abs(right - inset) > 1 || Math.Abs(bottom - inset) > 1)
            throw new InvalidOperationException($"{button.ToolTip} insets: {origin.Y}, {right}, {bottom}");
    }

    /// <summary>检查正文与底栏边距，说明换行或显示保存进度时仍与操作按钮垂直居中。</summary>
    /// <param name="dialog">已完成布局的编辑或导入窗口。</param>
    internal static void CheckDialogEdges(WorkspaceDialog dialog)
    {
        var bar = dialog.FooterBar;
        var note = dialog.FooterNote;
        var save = dialog.Accept;
        var cancel = dialog.CancelButton;
        var start = bar.TranslatePoint(new Point(), dialog);
        var bodyEnd = dialog.Body.TranslatePoint(new Point(0, dialog.Body.ActualHeight), bar);
        double right = dialog.ActualWidth - start.X - bar.ActualWidth;
        double bottom = dialog.ActualHeight - start.Y - bar.ActualHeight;
        if (Math.Abs(start.X - 10) > 1 || Math.Abs(right - 10) > 1 || Math.Abs(bottom - 10) > 1 ||
            Math.Abs(bodyEnd.Y + 10) > 1 || Math.Abs(bodyEnd.X) > 1 || Math.Abs(bar.ActualWidth - dialog.Body.ActualWidth) > 1)
            throw new InvalidOperationException($"Dialog bar insets: {start.X}, {-bodyEnd.Y}, {right}, {bottom}");

        var origin = save.TranslatePoint(new Point(), bar);
        double inset = bar.ActualWidth - origin.X - save.ActualWidth;
        double gap = origin.X - cancel.TranslatePoint(new Point(cancel.ActualWidth, 0), bar).X;
        if (Math.Abs(inset - 6) > 1 || Math.Abs(gap - 6) > 1 || origin.Y < 5 ||
            note.TranslatePoint(new Point(note.ActualWidth, 0), cancel).X > 0)
            throw new InvalidOperationException($"Dialog actions: top {origin.Y}, right {inset}, gap {gap}");
        foreach (var item in new FrameworkElement[] { note, cancel, save, dialog.SavingNote }.Where(item => item.IsVisible))
        {
            double center = item.TranslatePoint(new Point(0, item.ActualHeight / 2), bar).Y;
            if (item.ActualHeight <= 0 || Math.Abs(center - bar.ActualHeight / 2) > 1)
                throw new InvalidOperationException($"Dialog center: {item.Name} {center} / {bar.ActualHeight}");
        }
        if (dialog.DataContext is ServerEditorViewModel editor)
        {
            var view = Descendants(dialog).OfType<ServerEditor>().Single();
            CheckHeaderEdges(view.SelectionGroup, 3);
            var action = editor.IsTesting ? view.CancelTestButton : view.TestConnectionButton;
            var add = view.AddPackageButton;
            var offset = action.TranslatePoint(new Point(), add).Y;
            var edge = action.TranslatePoint(new Point(action.ActualWidth, 0), view.ConnectionPanel);
            if (!action.IsVisible || view.TestConnectionButton.IsVisible == view.CancelTestButton.IsVisible ||
                action.RenderSize != add.RenderSize || Math.Abs(offset) > 1 ||
                Math.Abs(view.ConnectionPanel.ActualWidth - edge.X - 3) > 1)
                throw new InvalidOperationException($"SSH header action {action.Name}: {action.RenderSize}, offset {offset}, right {view.ConnectionPanel.ActualWidth - edge.X}");
        }
    }

    /// <summary>在实际布局完成后检查部署包编辑区和服务预览的顶边与底边。</summary>
    /// <param name="dialog">正在显示的部署包编辑窗口。</param>
    static void CheckPackageEdges(WorkspaceDialog dialog)
    {
        dialog.UpdateLayout();
        CheckSelectionColors(dialog);
        var view = Descendants(dialog).OfType<PackageEditor>().Single();
        CheckHeaderEdges(view.UnitGroup, 6);
        if (view.EnvironmentGroup.IsVisible)
            CheckHeaderEdges(view.EnvironmentGroup, 3);
        var group = new[] { view.EntryGroup, view.EnvironmentGroup }.Single(item => item.IsVisible);
        if (view.SettingsGroup.Style != view.UnitGroup.Style || !view.SectionTabs.IsVisible)
            throw new InvalidOperationException("Package group header");
        var buttons = view.SectionTabs.Children.OfType<Ui.Button>().ToArray();
        var settings = view.SettingsGroup;
        double headerHeight = view.SettingsBody.TranslatePoint(new Point(), settings).Y - view.SettingsBody.Margin.Top;
        double previous = 0;
        foreach (var button in buttons)
        {
            var origin = button.TranslatePoint(new Point(), settings);
            if (Math.Abs(origin.X - previous - 6) > 1 || Math.Abs(origin.Y - 6) > 1 ||
                Math.Abs(headerHeight - origin.Y - button.ActualHeight - 6) > 1)
                throw new InvalidOperationException($"Package tab spacing: {origin.X - previous}, {origin.Y}, {headerHeight - origin.Y - button.ActualHeight}");
            previous = origin.X + button.ActualWidth;
        }
        if (buttons.Length != 2 || Math.Abs(settings.ActualWidth - previous - 6) > 1 ||
            Math.Abs(view.SettingsBody.TranslatePoint(new Point(), view.UnitBody).Y) > 1)
            throw new InvalidOperationException("Package tabs or panel alignment");
        if (view.ConnectionPanel.IsVisible)
        {
            CheckFieldIcons(view.ConnectionPanel, 6);
            var health = view.HealthField;
            var entry = view.EntryField;
            double gap = health.TranslatePoint(new Point(), view.NetPicker).Y - view.NetPicker.ActualHeight;
            double fieldBottom = health.TranslatePoint(new Point(0, health.ActualHeight), settings).Y;
            if (!health.IsVisible || health.IsReadOnly || Math.Abs(health.TranslatePoint(new Point(), entry).X) > 1 ||
                Math.Abs(health.ActualWidth - entry.ActualWidth) > 1 || Math.Abs(health.ActualHeight - entry.ActualHeight) > 1 ||
                Math.Abs(gap - 4) > 1 || dialog.ActualHeight >= 610 && fieldBottom > settings.ActualHeight + 1)
                throw new InvalidOperationException($"Health URL alignment: gap {gap}, bottom {fieldBottom}/{settings.ActualHeight}");
            double hintBottom = view.HealthHint.TranslatePoint(new Point(0, view.HealthHint.ActualHeight), settings).Y;
            if (view.HealthExample.IsVisible != (health.Text.Length == 0) ||
                dialog.ActualHeight >= 610 && settings.ActualHeight - hintBottom < 10)
                throw new InvalidOperationException($"Health hint or placeholder: {hintBottom}/{settings.ActualHeight}");
        }
        if (view.PublishPanel.IsVisible)
        {
            CheckFieldIcons(view.PublishPanel, 5);
            var startup = Descendants(view.PublishPanel).OfType<System.Windows.Controls.GroupBox>().Single(item => item.IsVisible);
            var title = Descendants(startup).OfType<FrameworkElement>().Single(item => item.Name == "SectionHeader");
            var content = (FrameworkElement)VisualTreeHelper.GetParent(title);
            var upper = MaterialDesignThemes.Wpf.GroupBoxAssist.GetHeaderPadding(startup);
            var lower = MaterialDesignThemes.Wpf.GroupBoxAssist.GetHeaderPadding(view.EnvironmentGroup);
            double height = content.ActualHeight + upper.Top + upper.Bottom;
            double expected = ((FrameworkElement)view.EnvironmentGroup.Header).ActualHeight + lower.Top + lower.Bottom;
            if (Math.Abs(height - expected) > 1 || Math.Abs(view.PublishPanel.ActualHeight - group.ActualHeight) > 1)
                throw new InvalidOperationException($"Startup and environment heights: {height}/{expected}, {view.PublishPanel.ActualHeight}/{group.ActualHeight}");
        }
        double top = view.SettingsGroup.TranslatePoint(new Point(), view.UnitGroup).Y;
        double bottom = view.SettingsGroup.TranslatePoint(new Point(0, view.SettingsGroup.ActualHeight), view.UnitGroup).Y - view.UnitGroup.ActualHeight;
        if (Math.Abs(top) > 1 || Math.Abs(bottom) > 1)
            throw new InvalidOperationException($"{group.Name} edge offsets {top}, {bottom}");
    }

    /// <summary>检查 Snet 属性面板中每个可见字段都有独立且匹配的图标。</summary>
    /// <param name="panel">正在显示的属性面板。</param>
    /// <param name="minimum">当前编辑模式至少需要呈现的属性数量。</param>
    internal static void CheckFieldIcons(FrameworkElement panel, int minimum)
    {
        var labels = Descendants(panel).OfType<System.Windows.Controls.Label>().Where(label => label.IsVisible &&
            System.Windows.Data.BindingOperations.GetBinding(label, System.Windows.Controls.ContentControl.ContentProperty)?.Source is PropertyItem).ToArray();
        if (labels.Length < minimum)
            throw new InvalidOperationException($"Only {labels.Length} field labels, expected at least {minimum}");
        foreach (var label in labels)
        {
            var glyph = Descendants(label).OfType<MaterialDesignThemes.Wpf.PackIcon>().Single();
            if (!glyph.IsVisible || glyph.ActualWidth <= 0 || glyph.Kind == MaterialDesignThemes.Wpf.PackIconKind.Tune)
                throw new InvalidOperationException($"Missing field icon: {label.Content}");
        }
    }

    /// <summary>通过 Snet 实际消息框按钮验证确认与取消两条分支，不调用远端操作。</summary>
    /// <param name="window">消息框所属的窗口。</param>
    /// <param name="dialogs">Snet 对话框适配器。</param>
    /// <param name="confirm">模拟确认或取消操作。</param>
    /// <returns>完成按钮交互验证的任务。</returns>
    static async Task CheckMessageBoxAsync(MainWindow window, IDesktopDialogs dialogs, bool confirm)
    {
        var title = App.Translate("VerifySSHHostKey");
        var message = new Target { Host = "192.0.2.1" }.HostKeyPrompt("DEMO000000000000000000000000000000000000000");
        if (confirm)
        {
            title = App.Translate("确认批量部署");
            message = string.Join("\n", Enumerable.Range(1, 100).Select(i => $"Demo {i} · 192.0.2.{i} / monitor.service, worker.service"));
        }
        var pending = dialogs.ConfirmAsync(title, message);
        // 首次加载模板以及缩放窗口之后，弹出层的正文可能晚于宿主挂载。
        Snet.Windows.Controls.message.OKCancel? content = null;
        var timeout = System.Diagnostics.Stopwatch.StartNew();
        while (timeout.Elapsed < TimeSpan.FromSeconds(5))
        {
            await Task.Delay(80);
            if (pending.IsCompleted)
                throw new InvalidOperationException($"Unexpected message close: {await pending}");
            var host = Descendants(window).OfType<MaterialDesignThemes.Wpf.DialogHost>().SingleOrDefault(item => item.IsOpen);
            if (host?.DialogContent is not Snet.Windows.Controls.message.OKCancel { IsLoaded: true } dialog)
                continue;
            var box = Descendants(dialog).OfType<System.Windows.Controls.TextBox>().FirstOrDefault(item => item.IsReadOnly);
            if (box?.Text.ReplaceLineEndings("\n") != message || box.ActualHeight <= 0)
                continue;
            content = dialog;
            break;
        }
        if (content == null)
            throw new InvalidOperationException("Snet message text not ready");
        await Task.Delay(300);
        if (!confirm)
            Capture(content, "confirmation.png");
        var button = Descendants(content).OfType<System.Windows.Controls.Button>().Single(item => Equals(item.CommandParameter, confirm));
        if (confirm)
        {
            Capture(content, "batch-confirm.png");
            var body = Descendants(content).OfType<System.Windows.Controls.TextBox>().Single(box => box.IsReadOnly);
            if (content.ActualHeight >= window.ActualHeight || body.ExtentHeight <= body.ViewportHeight)
                throw new InvalidOperationException($"Batch message height {content.ActualHeight}, {body.ExtentHeight}/{body.ViewportHeight}");
            body.ScrollToEnd();
            await Task.Delay(100);
            if (body.VerticalOffset <= 0 || body.GetLastVisibleLineIndex() < body.LineCount - 1)
                throw new InvalidOperationException("Cannot review last server");
        }
        // 无鼠标输入的离线预览中，命令可执行状态可能晚于弹窗正文更新。
        for (int attempt = 0; !button.IsEnabled && attempt < 20; attempt++)
        {
            System.Windows.Input.CommandManager.InvalidateRequerySuggested();
            await Task.Delay(100);
        }
        if (!button.IsEnabled)
            throw new InvalidOperationException($"Disabled {confirm}, content {content.IsEnabled} {content.IsVisible}, route {MaterialDesignThemes.Wpf.DialogHost.CloseDialogCommand.CanExecute(confirm, button)}");
        var peer = new System.Windows.Automation.Peers.ButtonAutomationPeer(button);
        ((System.Windows.Automation.Provider.IInvokeProvider)peer).Invoke();
        if (await pending.WaitAsync(TimeSpan.FromSeconds(3)) != confirm)
            throw new InvalidOperationException("Unexpected message result");
        await Task.Delay(200);
    }

    /// <summary>确保工作台卡片、日志与编辑区同步使用 Snet 当前窗口画刷。</summary>
    /// <param name="window">已完成主题切换的工作台。</param>
    static void VerifyTheme(MainWindow window)
    {
        var background = (SolidColorBrush)window.FindResource("WindowBackgroundBrush");
        var workbench = Descendants(window).OfType<Workbench>().Single();
        foreach (var key in new[] { "PaletteLightBlueBrush", "PaletteCyanBrush", "SystemFillColorSuccessBrush", "SystemFillColorCriticalBrush", "SystemFillColorCautionBrush" })
        {
            var raw = ((SolidColorBrush)workbench.FindResource(key)).Color;
            var ink = workbench.LogTheme.AccessibleInk(raw, background.Color);
            if (LogEditorTheme.Contrast(ink, background.Color) < 4.5)
                throw new InvalidOperationException("Log contrast " + key);
        }
        var editor = workbench.OutputBox;
        var details = workbench.ServerDetails;
        window.UpdateLayout();
        CheckWorkspaceEdges(workbench);
        var headers = Descendants(workbench).OfType<System.Windows.Controls.Grid>()
            .Where(grid => grid.IsVisible && grid.RowDefinitions.Count == 1 && grid.RowDefinitions[0].SharedSizeGroup == "WorkspaceHeader")
            .Select(grid => grid.ActualHeight).ToArray();
        if (details.IsVisible && (headers.Length != 4 || headers.Min() <= 0 || headers.Max() - headers.Min() > 0.5))
            throw new InvalidOperationException("Workspace header heights: " + string.Join(", ", headers));
        if (details.IsVisible)
        {
            foreach (var group in Descendants(workbench).OfType<System.Windows.Controls.GroupBox>().Where(group =>
                group.IsVisible && group.Header is System.Windows.Controls.Grid grid &&
                grid.RowDefinitions.Count == 1 && grid.RowDefinitions[0].SharedSizeGroup == "WorkspaceHeader"))
                CheckHeaderEdges(group, 9);
            var bar = workbench.NavigationBar;
            var tabs = Descendants(bar).OfType<Ui.Button>().ToArray();
            // 磁盘页沿用文件管理入口的编号和绑定。
            if (!tabs.TakeLast(4).Select(tab => tab.CommandParameter as string).SequenceEqual(["4", "5", "6", "3"]))
                throw new InvalidOperationException("Expected Versions, Terminal, Disks, Settings at the end of navigation");
        }
        if (workbench.DataContext is MainWindowModel { HasServers: true } model &&
            (!details.IsVisible || details.Style != workbench.FindResource("WorkspaceGroup") ||
             details.Header is not FrameworkElement header ||
             !Descendants(header).OfType<Ui.Button>().Any(button => button.IsVisible && button.Command == model.EditCommand)))
            throw new InvalidOperationException("Server details group header");
        if ((editor.Background as SolidColorBrush)?.Color != background.Color || (editor.TextArea.Background as SolidColorBrush)?.Color != background.Color ||
            !Descendants(workbench).OfType<System.Windows.Controls.GroupBox>().Any(group => group.IsVisible && (group.Background as SolidColorBrush)?.Color == background.Color))
            throw new InvalidOperationException($"Snet theme mismatch {background}, log {editor.Background}, text {editor.TextArea.Background}");
    }

    /// <summary>核对上下栏、正文卡片及工作区四周的实际间距，避免局部修改挤压相邻区域。</summary>
    /// <param name="view">已完成度量和排列的工作台。</param>
    static void CheckWorkspaceEdges(Workbench view)
    {
        Rect Bounds(FrameworkElement element) => new(element.TranslatePoint(new Point(), view), element.RenderSize);
        var top = Bounds(view.CommandBar);
        var bottom = Bounds(view.StatusBar);
        var log = Bounds(view.ActivityGroup);
        var packages = Bounds(view.PackagesGroup);
        var servers = Bounds(view.ServerPane.ServersGroup);
        double[] gaps =
        [
            top.Left, top.Top, view.ActualWidth - top.Right,
            bottom.Left, view.ActualHeight - bottom.Bottom, view.ActualWidth - bottom.Right,
            log.Left, packages.Top - top.Bottom, packages.Left - log.Right, view.ActualWidth - packages.Right,
            servers.Top - packages.Bottom, bottom.Top - log.Bottom, bottom.Top - servers.Bottom
        ];
        if (gaps.Any(gap => Math.Abs(gap - 10) > 1))
            throw new InvalidOperationException("Workspace gaps: " + string.Join(", ", gaps));
        if (view.ServerDetails.IsVisible)
        {
            CheckNavigationSpacing(view);
            if (view.MonitorPanel.IsVisible)
                CheckMonitorEdges(view);
            var details = Bounds(view.ServerDetails);
            if (Math.Abs(details.Top - top.Bottom - 10) > 1 || Math.Abs(log.Top - details.Bottom - 10) > 1 ||
                Math.Abs(details.Left - top.Left) > 1 || Math.Abs(packages.Left - details.Right - 10) > 1)
                throw new InvalidOperationException("Details card edges: " + details);
        }
        var actions = Descendants(view.CommandBar).OfType<Ui.Button>().ToArray();
        var model = (MainWindowModel)view.DataContext;
        var end = Bounds(view.RolloutButton);
        if (actions[^1] != view.RolloutButton || actions[^2].Command != model.ExportCommand ||
            view.RolloutButton.Command != model.RolloutCommand || !view.RolloutButton.IsVisible ||
            Math.Abs(end.Left - Bounds(actions[^2]).Right - 6) > 1 || Math.Abs(top.Right - end.Right - 6) > 1 ||
            Math.Abs(end.Top - top.Top - 6) > 1 || Math.Abs(top.Bottom - end.Bottom - 6) > 1 || Bounds(view.ProjectPicker).Height != end.Height)
            throw new InvalidOperationException("Command bar alignment");
    }

    /// <summary>打开实际导出菜单，检查备份和共享清单的独立入口。离线测试不访问本机配置。</summary>
    /// <param name="view">当前工作台。</param>
    /// <param name="model">演示会话的命令源。</param>
    /// <returns>菜单完成打开及关闭的任务。</returns>
    static async Task CheckExportMenuAsync(Workbench view, MainWindowModel model)
    {
        var peer = new System.Windows.Automation.Peers.ButtonAutomationPeer(view.ExportButton);
        ((System.Windows.Automation.Provider.IInvokeProvider)peer).Invoke();
        var menu = view.ExportMenu;
        var popup = await MenuPreviewChecks.FlyoutAsync(menu);
        if (!menu.IsOpen || menu.Content is not FrameworkElement { IsVisible: true } body)
            throw new InvalidOperationException("Export menu did not open");
        var actions = Descendants(body).OfType<Ui.Button>().ToArray();
        if (actions.Length != 2 || actions.Any(action => action.Command != model.ExportCommand || !action.IsVisible) ||
            !actions.Select(action => action.CommandParameter).SequenceEqual(["backup", "manifest"]))
            throw new InvalidOperationException("Missing encrypted backup or portable JSON action");
        Capture((FrameworkElement)popup.Child, "export-menu.png");
        model.ExportMenuOpen = false;
        await MenuPreviewChecks.FlyoutAsync(menu, false);
        if (menu.IsOpen)
            throw new InvalidOperationException("Export menu stayed open");
    }

    /// <summary>从工具栏打开共享策略，确认或取消后必须保留服务器选择和当前页。</summary>
    /// <param name="window">离线演示窗口。</param>
    /// <param name="model">提供策略值和当前选择的工作台模型。</param>
    /// <param name="apply">是否应用修改后的批次和备份策略。</param>
    /// <returns>弹窗交互和布局检查任务。</returns>
    static async Task CheckRolloutAsync(MainWindow window, MainWindowModel model, bool apply)
    {
        var before = model.Current;
        int tab = model.Tab;
        int limit = model.ParallelLimit;
        bool stop = model.StopAfterFailure;
        bool cleanup = model.AutoCleanBackups;
        int retention = model.BackupRetentionCount;
        var check = InspectRolloutAsync(window, model, apply);
        model.RolloutCommand.Execute(null);
        await check;
        if (model.Current != before || model.Tab != tab || model.ParallelLimit != (apply ? limit + 1 : limit) ||
            model.StopAfterFailure != (apply ? !stop : stop) || model.AutoCleanBackups != (apply || cleanup) ||
            model.BackupRetentionCount != (apply ? 4 : retention) || model.BackupRetentionLimit != (apply ? 4 : cleanup ? retention : 0))
            throw new InvalidOperationException("Rollout dialog changed selection or failed to apply/cancel");
    }

    /// <summary>验证策略副本、上下限、动态批数、缩小窗口及确认操作。</summary>
    /// <param name="owner">弹窗所属的演示窗口。</param>
    /// <param name="model">提供当前批次和备份策略的工作台模型。</param>
    /// <param name="apply">是否确认本次修改。</param>
    /// <returns>弹窗检查任务。</returns>
    static async Task InspectRolloutAsync(MainWindow owner, MainWindowModel model, bool apply)
    {
        int count = model.Summary.Total;
        int limit = model.ParallelLimit;
        bool stop = model.StopAfterFailure;
        await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ContextIdle);
        var dialog = owner.OwnedWindows.OfType<WorkspaceDialog>().Single();

        // 常规和最小窗口都应使用贴边分隔线，所有行共用同一左右留白。
        void CheckRolloutEdges()
        {
            var title = Descendants(dialog.Body).OfType<System.Windows.Controls.Border>().Single(item => item.Name == "RolloutBar");
            var grid = (System.Windows.Controls.Grid)title.Parent;
            var backup = grid.Children.OfType<System.Windows.Controls.Border>().Single(item => item.Name == "BackupBar");
            if (!backup.IsVisible || backup.BorderThickness != title.BorderThickness || backup.BorderBrush == null ||
                Math.Abs(backup.ActualWidth - grid.ActualWidth) > 1 || Math.Abs(backup.ActualHeight - title.ActualHeight) > 1)
                throw new InvalidOperationException($"Rollout headers differ: {title.RenderSize}, {backup.RenderSize}");
            if (!title.IsVisible || title.ActualHeight < 44 || title.BorderBrush == null ||
                title.BorderThickness != new Thickness(0, 0, 0, 1) || Math.Abs(title.ActualWidth - grid.ActualWidth) > 1)
                throw new InvalidOperationException($"Rollout title {title.RenderSize}, content {grid.RenderSize}");
            foreach (FrameworkElement row in grid.Children)
            {
                var content = row is System.Windows.Controls.Border { Child: FrameworkElement child } ? child : row;
                var left = content.TranslatePoint(new Point(), grid).X;
                var right = grid.ActualWidth - left - content.ActualWidth;
                if (Math.Abs(left - 12) > 1 || Math.Abs(right - 12) > 1)
                    throw new InvalidOperationException($"Rollout row {System.Windows.Controls.Grid.GetRow(row)} insets: {left}, {right}");
            }
        }

        try
        {
            dialog.UpdateLayout();
            CheckDialogEdges(dialog);
            CheckRolloutEdges();
            var editor = (RolloutEditorViewModel)dialog.DataContext;
            var mode = Descendants(dialog.Body).OfType<Ui.Button>().Single(button => button.Command == editor.ModeCommand);
            foreach (var expected in new[] { DeploymentMode.Full, DeploymentMode.Incremental, DeploymentMode.Auto })
            {
                mode.Command.Execute(null);
                dialog.UpdateLayout();
                if (!mode.IsVisible || editor.TransferMode != expected ||
                    Descendants(mode).OfType<TextBlockEx>().Single().Text != editor.ModeLabel)
                    throw new InvalidOperationException("Upload mode switch");
            }
            var toggle = Descendants(dialog.Body).OfType<Ui.ToggleSwitch>().Single(item => item.Name == "StopOnFailure");
            var cleanup = Descendants(dialog.Body).OfType<Ui.ToggleSwitch>().Single(item => item.Name == "CleanBackups");
            var input = Descendants(dialog.Body).OfType<TextBoxEx>().Single(item => item.Name == "RetentionInput");
            var stepper = Descendants(dialog.Body).OfType<Ui.Button>().ToArray();
            var less = stepper.Single(item => item.Command == editor.LessCommand);
            var more = stepper.Single(item => item.Command == editor.MoreCommand);
            var fewer = stepper.Single(item => item.Command == editor.FewerBackupsCommand);
            var extra = stepper.Single(item => item.Command == editor.MoreBackupsCommand);
            foreach (var action in new FrameworkElement[] { less, more, toggle, cleanup, fewer, input, extra })
            {
                var label = Descendants((FrameworkElement)action.Parent).OfType<TextBlockEx>().First();
                double center = label.TranslatePoint(new Point(0, label.ActualHeight / 2), action).Y;
                if (!action.IsVisible || Math.Abs(center - action.ActualHeight / 2) > 1)
                    throw new InvalidOperationException($"Rollout row label misaligned: {label.Text}");
            }
            if (editor.ParallelLimit != limit || toggle.IsChecked != stop || editor.BatchCount != (count + limit - 1) / limit)
                throw new InvalidOperationException("Rollout initial values");
            if (cleanup.IsChecked != model.AutoCleanBackups || input.IsEnabled != model.AutoCleanBackups ||
                editor.BackupRetentionCount != model.BackupRetentionCount || input.Text != editor.BackupRetentionText ||
                !dialog.Accept.IsEnabled || (!model.AutoCleanBackups && (fewer.IsEnabled || extra.IsEnabled)))
                throw new InvalidOperationException("Backup initial values");
            if (!apply)
            {
                Capture(dialog, "policy.png");
                dialog.Width = dialog.MinWidth;
                dialog.Height = dialog.MinHeight;
                await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ContextIdle);
                dialog.UpdateLayout();
                CheckDialogEdges(dialog);
                CheckRolloutEdges();
                var panel = Descendants(dialog).OfType<Ui.DynamicScrollViewer>().Single(item => item.Name == "RolloutPanel");
                if (panel.ViewportHeight <= 0 || (panel.ExtentHeight > panel.ViewportHeight + 1 &&
                    panel.ComputedVerticalScrollBarVisibility != Visibility.Visible))
                    throw new InvalidOperationException("Rollout settings clipped");
                Capture(dialog, "policy-small.png");
            }
            for (int i = 0; i < 12; i++)
                less.Command.Execute(null);
            if (less.IsEnabled || !more.IsEnabled || editor.ParallelLimit != 1 || editor.BatchCount != count)
                throw new InvalidOperationException("Rollout minimum");
            for (int i = 0; i < 12; i++)
                more.Command.Execute(null);
            if (more.IsEnabled || !less.IsEnabled || editor.ParallelLimit != 12)
                throw new InvalidOperationException("Rollout maximum");
            for (int i = 12; i > limit + 1; i--)
                less.Command.Execute(null);
            toggle.SetCurrentValue(Ui.ToggleSwitch.IsCheckedProperty, !stop);
            if (editor.StopAfterFailure == stop || editor.BatchCount != (count + limit) / (limit + 1))
                throw new InvalidOperationException("Rollout bindings");
            cleanup.SetCurrentValue(Ui.ToggleSwitch.IsCheckedProperty, true);
            await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ContextIdle);
            if (!input.IsEnabled || !editor.AutoCleanBackups || !fewer.IsEnabled || !extra.IsEnabled)
                throw new InvalidOperationException("Backup retention controls disabled");
            foreach (string invalid in new[] { "", "0", "-1", "101", "1.5", "x" })
            {
                input.SetCurrentValue(TextBoxEx.TextProperty, invalid);
                await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ContextIdle);
                if (editor.CanApply || dialog.Accept.IsEnabled || fewer.IsEnabled || extra.IsEnabled)
                    throw new InvalidOperationException($"Invalid backup retention accepted: {invalid}");
            }
            cleanup.SetCurrentValue(Ui.ToggleSwitch.IsCheckedProperty, false);
            await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ContextIdle);
            if (input.IsEnabled || fewer.IsEnabled || extra.IsEnabled || !dialog.Accept.IsEnabled ||
                input.Text != model.BackupRetentionCount.ToString(System.Globalization.CultureInfo.InvariantCulture))
                throw new InvalidOperationException("Disabling cleanup should restore the previous valid count");
            cleanup.SetCurrentValue(Ui.ToggleSwitch.IsCheckedProperty, true);
            input.SetCurrentValue(TextBoxEx.TextProperty, "2");
            await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ContextIdle);
            fewer.Command.Execute(null);
            if (editor.BackupRetentionCount != 1 || fewer.IsEnabled || !extra.IsEnabled)
                throw new InvalidOperationException("Backup minimum");
            input.SetCurrentValue(TextBoxEx.TextProperty, "99");
            await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ContextIdle);
            extra.Command.Execute(null);
            if (editor.BackupRetentionCount != 100 || !fewer.IsEnabled || extra.IsEnabled)
                throw new InvalidOperationException("Backup maximum");
            input.SetCurrentValue(TextBoxEx.TextProperty, "4");
            await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ContextIdle);
            if (editor.BackupRetentionCount != 4 || !dialog.Accept.IsEnabled || !fewer.IsEnabled || !extra.IsEnabled)
                throw new InvalidOperationException("Backup retention input");
            if (apply)
                dialog.Accept.Command.Execute(null);
        }
        finally
        {
            if (dialog.IsVisible)
                dialog.Close();
        }
    }

    /// <summary>核对监控工具栏分隔线贴边、控件居中以及图表内外间距。</summary>
    /// <param name="view">正在展示演示图表的工作台。</param>
    static void CheckMonitorEdges(Workbench view)
    {
        var panel = view.MonitorPanel;
        Rect Bounds(FrameworkElement element) => new(element.TranslatePoint(new Point(), panel), element.RenderSize);
        var tabs = Bounds(view.NavigationBar);
        var bar = Bounds(view.MonitorBar);
        var button = Bounds(view.MonitorToggle);
        var icon = Bounds(view.MonitorIcon);
        if (view.MonitorBar.BorderThickness != new Thickness(0, 0, 0, 1) || Math.Abs(bar.Top - tabs.Bottom) > 1 ||
            Math.Abs(bar.Left - tabs.Left) > 1 || Math.Abs(bar.Right - tabs.Right) > 1 ||
            Math.Abs(button.Top - bar.Top - 4) > 1 || Math.Abs(bar.Bottom - 1 - button.Bottom - 4) > 1 ||
            Math.Abs(bar.Right - button.Right - 4) > 1 || Math.Abs(icon.Top + icon.Height / 2 - button.Top - button.Height / 2) > 1)
            throw new InvalidOperationException($"Monitor bar {bar}, tabs {tabs}, pause {button}, icon {icon}");
        var cards = Descendants(view.MonitorCards).OfType<System.Windows.Controls.GroupBox>().Where(card => card.IsVisible).Select(Bounds).ToArray();
        if (cards.Length is not (2 or 4))
            throw new InvalidOperationException($"Unexpected monitor card count: {cards.Length}");
        double[] gaps = [cards[0].Left, cards[0].Top - bar.Bottom, cards[1].Left - cards[0].Right,
            panel.ActualWidth - cards[1].Right, panel.ActualHeight - cards[^1].Bottom];
        if (gaps.Any(gap => Math.Abs(gap - 8) > 1) || Math.Abs(icon.Left - cards[0].Left) > 1 ||
            cards.Length == 4 && Math.Abs(cards[2].Top - cards[0].Bottom - 8) > 1)
            throw new InvalidOperationException("Monitor card gaps: " + string.Join(", ", gaps));
    }

    /// <summary>核对两类摘要行的选中竖线，不允许占用点击区域或改变上下留白。</summary>
    /// <param name="row">已完成布局的服务器或部署包行。</param>
    /// <param name="name">该行内选中标记的名称。</param>
    static void CheckSelectionMarker(System.Windows.Controls.ListViewItem row, string name)
    {
        var marker = Descendants(row).OfType<System.Windows.Controls.Border>().SingleOrDefault(item => item.Name == name);
        if (marker == null || marker.IsVisible != row.IsSelected || marker.IsHitTestVisible)
            throw new InvalidOperationException($"Incorrect selection marker: {name}");
        if (!row.IsSelected)
            return;
        var position = marker.TranslatePoint(new Point(), row);
        var primary = (SolidColorBrush)row.FindResource("TextFillColorPrimaryBrush");
        if (Math.Abs(position.X - 2) > 1 || Math.Abs(position.Y - 4) > 1 || Math.Abs(marker.ActualWidth - 3) > 1 ||
            Math.Abs(row.ActualHeight - marker.ActualHeight - 8) > 1 || (marker.Background as SolidColorBrush)?.Color != primary.Color)
            throw new InvalidOperationException($"Selection marker layout or color mismatch: {name} {position}, {marker.RenderSize}");
    }

    /// <summary>以实际文字边界核对服务器行图标，防止退回仅与首行对齐。</summary>
    /// <param name="window">包含演示服务器的主窗口。</param>
    static void CheckServerIcon(MainWindow window)
    {
        var list = Descendants(window).OfType<Workbench>().Single().ServerPane.Servers;
        var container = (FrameworkElement)list.Parent;
        if (Math.Abs(list.TranslatePoint(new Point(), container).Y - list.Margin.Top) > 1)
            throw new InvalidOperationException("Unexpected gap above the server list");
        var row = (System.Windows.Controls.ListViewItem)list.ItemContainerGenerator.ContainerFromIndex(0);
        CheckSelectionMarker(row, "ServerSelection");
        var model = (ServerRowViewModel)row.DataContext;
        var icon = Descendants(row).OfType<MaterialDesignThemes.Wpf.PackIcon>()
            .Single(item => item.Kind == MaterialDesignThemes.Wpf.PackIconKind.Server);
        var labels = Descendants(row).OfType<TextBlockEx>().Where(item => item.IsVisible).ToArray();
        var top = labels.Single(item => item.Text == model.Server.Name).TranslatePoint(new Point(), row);
        var address = labels.Single(item => item.Text == model.Connection);
        var bottom = address.TranslatePoint(new Point(0, address.ActualHeight), row);
        var center = icon.TranslatePoint(new Point(icon.ActualWidth, icon.ActualHeight / 2), row);
        if (!icon.IsVisible || Math.Abs(center.Y - (top.Y + bottom.Y) / 2) > 1 ||
            Math.Abs(top.X - bottom.X) > 1 || Math.Abs(top.X - center.X - 12) > 1)
            throw new InvalidOperationException($"Server row alignment: {top}, {center}, {bottom}");
    }

    /// <summary>用离线记录复核无显卡、首帧、短历史和缩放，随后恢复演示数据。</summary>
    /// <param name="window">需要调整尺寸的演示窗口。</param>
    /// <param name="model">持有离线采样历史的工作台。</param>
    /// <param name="compact">主窗口 XAML 指定的最小尺寸。</param>
    /// <returns>验证曲线并还原窗口的任务。</returns>
    static async Task CheckMetricLayoutAsync(MainWindow window, MainWindowModel model, Size compact)
    {
        var history = model.Current!.History;
        var saved = history.ToArray();
        double width = window.Width, height = window.Height;
        try
        {
            history.Add(Sample.Parse("24 51 64\n226492416 536870912\ngpu-error:124"));
            model.TabCommand.Execute("1");
            await Task.Delay(150);
            if (model.Metrics.Count != 4 || !double.IsNaN(model.Metrics[2].Points[^1].Y))
                throw new InvalidOperationException($"GPU timeout removed metrics: {model.Metrics.Count}");
            Capture(window, "gpu-timeout.png");
            history.Add(saved[^1] with { At = DateTime.Now });
            model.TabCommand.Execute("1");
            await Task.Delay(150);
            if (model.Metrics.Count != 4 || double.IsNaN(model.Metrics[2].Points[^1].Y))
                throw new InvalidOperationException("GPU recovery");
            var gpu = new MetricViewModel("GPU 0", sample => sample.Gpus.FirstOrDefault()?.Load);
            gpu.Update([saved[0], saved[1] with { Gpus = [] }, saved[2]]);
            if (!double.IsNaN(gpu.Points[1].Y))
                throw new InvalidOperationException("Missing GPU value");
            history.Clear();
            history.Add(new Sample(8.1, 10, 30.2, "19.2 / 467.3 GiB", [], DateTime.Now.AddSeconds(-8)));
            model.TabCommand.Execute("1");
            // 等待模板替换和布局完成，避免慢速机器仍显示上一帧的显卡容器。
            for (int attempt = 0; ; attempt++)
            {
                await Task.Delay(100);
                window.UpdateLayout();
                var charts = Descendants(window).OfType<MetricChart>().Where(chart => chart.IsVisible).ToArray();
                const double minimumHeight = 150;
                if (charts.Length == 2 && charts.All(chart => chart.Points?.Count == 1 && chart.ActualHeight >= minimumHeight && chart.ActualWidth >= 100))
                    break;
                if (attempt >= 24)
                    throw new InvalidOperationException($"First sample layout at {window.ActualHeight}, minimum {minimumHeight}: " + string.Join(", ", charts.Select(chart => $"{chart.Points?.Count} points @ {chart.ActualHeight}px")));
            }
            Capture(window, "monitor-first.png");
            foreach (double load in new[] { 15.6, 9.5, 12.7, 8.1 })
                history.Add(history[^1] with { Cpu = load, Ram = 10 + (load - 8.1) / 5, At = history[^1].At.AddSeconds(2) });
            model.TabCommand.Execute("1");
            await Task.Delay(150);
            if (model.Metrics.Any(metric => metric.Points.Count != 5 || metric.Points[0].X != 0 || metric.Points[^1].X != 1))
                throw new InvalidOperationException("Short history does not use full width");
            Capture(window, "monitor-cpu.png");
            window.MinWidth = compact.Width;
            window.MinHeight = compact.Height;
            window.Width = compact.Width;
            window.Height = compact.Height;
            await Task.Delay(250);
            if (Math.Abs(window.ActualWidth - compact.Width) > 1 || Math.Abs(window.ActualHeight - compact.Height) > 1)
                throw new InvalidOperationException($"Compact layout size {window.RenderSize}, expected {compact}");
            CheckServerIcon(window);
            CheckWorkspaceEdges(Descendants(window).OfType<Workbench>().Single());
            Capture(window, "monitor-small.png");
            var small = Descendants(window).OfType<MetricChart>().Where(chart => chart.IsVisible).ToArray();
            if (small.Length != 2 || small.Any(chart => chart.ActualHeight <= 74 || chart.ActualWidth < 100))
                throw new InvalidOperationException("Resized CPU layout");
            await CheckServerToolsAsync(window, model, true);
        }
        finally
        {
            window.MinWidth = width;
            window.MinHeight = height;
            window.Width = width;
            window.Height = height;
            history.Clear();
            history.AddRange(saved);
            model.TabCommand.Execute("1");
        }
        await Task.Delay(200);
    }

    /// <summary>核对已加载模板里的图标、主要文本和开关颜色，保留状态图标的语义色。</summary>
    /// <param name="root">要检查的工作台或弹窗视图。</param>
    static void CheckSelectionColors(FrameworkElement root)
    {
        var primary = (SolidColorBrush)root.FindResource("TextFillColorPrimaryBrush");
        foreach (var element in Descendants(root).OfType<FrameworkElement>().Where(item => item.IsVisible))
        {
            if (element is MaterialDesignThemes.Wpf.PackIcon icon && icon.IsEnabled)
            {
                var expected = icon.Kind switch
                {
                    MaterialDesignThemes.Wpf.PackIconKind.CheckCircleOutline when icon.DataContext is PackageChoice { Selected: true } or ServerRowViewModel { Success: true } or PreflightResult { Passed: true }
                        => (SolidColorBrush)root.FindResource("SystemFillColorSuccessBrush"),
                    MaterialDesignThemes.Wpf.PackIconKind.AlertCircleOutline when icon.DataContext is ServerRowViewModel { Failure: true } or PreflightResult { Failed: true } or PackageChoice { HasSourceProblem: true }
                        => (SolidColorBrush)root.FindResource("SystemFillColorCriticalBrush"),
                    MaterialDesignThemes.Wpf.PackIconKind.DeleteOutline when icon.DataContext is PackageChoice
                        => (SolidColorBrush)root.FindResource("SystemFillColorCriticalBrush"),
                    _ => primary
                };
                var source = DependencyPropertyHelper.GetValueSource(icon, System.Windows.Controls.Control.ForegroundProperty);
                if (source.BaseValueSource == BaseValueSource.Inherited || (icon.Foreground as SolidColorBrush)?.Color != expected.Color)
                    throw new InvalidOperationException($"Icon {icon.Kind}: {source.BaseValueSource} {icon.Foreground}, expected {expected}");
            }
            if (element is TextBlockEx text && text.Style != null && text.Style == text.TryFindResource("PrimaryText") &&
                (text.Foreground as SolidColorBrush)?.Color != primary.Color)
                throw new InvalidOperationException("Primary label color");
            if (element is Ui.ToggleSwitch toggle && toggle.IsChecked == true &&
                toggle.TryFindResource("ToggleSwitchFillOn") is SolidColorBrush track && track.Color != primary.Color)
                throw new InvalidOperationException($"Checked switch color {track.Color}, expected {primary.Color}");
        }
    }

    /// <summary>模拟选中版本记录后按钮前景色改变，检查时钟图标与同排文字是否独立取色。</summary>
    /// <param name="window">已打开版本记录的窗口。</param>
    /// <param name="model">工作台绑定源。</param>
    static void CheckHistoryIcon(MainWindow window, MainWindowModel model)
    {
        var button = Descendants(window).OfType<Ui.Button>().Single(item => item.Command == model.TabCommand && Equals(item.CommandParameter, "4"));
        var icon = Descendants(button).OfType<MaterialDesignThemes.Wpf.PackIcon>().Single();
        var primary = (SolidColorBrush)window.FindResource("TextFillColorPrimaryBrush");
        button.Focus();
        button.Foreground = primary.Color.R > 128 ? Brushes.Black : Brushes.White;
        try
        {
            window.UpdateLayout();
            Capture(window, "history.png");
            if ((icon.Foreground as SolidColorBrush)?.Color != primary.Color)
                throw new InvalidOperationException($"History icon inherited {icon.Foreground}, expected {primary}");
        }
        finally
        {
            button.ClearValue(System.Windows.Controls.Control.ForegroundProperty);
        }
    }

    /// <summary>校验部署包行的四边内距以及独立按钮命中区域，避免行内再画一层背景。</summary>
    /// <param name="row">工作台或服务器编辑器中已完成布局的部署包行。</param>
    /// <param name="serverSurface">工作台的服务器行背景，编辑器独立使用等宽内边距。</param>
    internal static void CheckPackageRow(FrameworkElement row, System.Windows.Controls.Border? serverSurface = null)
    {
        var surface = Descendants(row).OfType<System.Windows.Controls.Border>().Single(item => item.Name == "RowSurface");
        if (serverSurface != null && Math.Abs(surface.ActualHeight - serverSurface.ActualHeight) > 1)
            throw new InvalidOperationException($"Row height mismatch: package {surface.ActualHeight}, server {serverSurface.ActualHeight}");
        var content = surface.Child;
        var bounds = content.TransformToAncestor(surface).TransformBounds(new Rect(content.RenderSize));
        double[] padding = [bounds.Left, bounds.Top, surface.ActualWidth - bounds.Right, surface.ActualHeight - bounds.Bottom];
        var inset = serverSurface?.Padding ?? new Thickness(10);
        double[] expected = [inset.Left, inset.Top, inset.Right, inset.Bottom];
        if (padding.Min() <= 0 || padding.Where((value, index) => Math.Abs(value - expected[index]) > 1).Any() || row.Margin != new Thickness(4))
            throw new InvalidOperationException("Uneven package row spacing: " + string.Join(", ", padding));
        foreach (var button in Descendants(row).OfType<Ui.Button>().Where(item => item.IsVisible && item.IsEnabled))
        {
            var center = button.TranslatePoint(new Point(button.ActualWidth / 2, button.ActualHeight / 2), row);
            if (serverSurface != null && Math.Abs(center.Y - row.ActualHeight / 2) > 1)
                throw new InvalidOperationException($"Package action is off-center: {button.ToolTip}");
            if (row.InputHitTest(center) is not DependencyObject hit || (hit != button && !button.IsAncestorOf(hit)) ||
                VisualTreeHelper.GetChild(button, 0) is not System.Windows.Controls.Grid { Background: SolidColorBrush { Color.A: 0 } })
                throw new InvalidOperationException($"Nested background or blocked package action: {button.ToolTip}");
        }
    }

    /// <summary>核对行尾只保留一个更多按钮，菜单中的访问入口与服务器关联保持一致。</summary>
    /// <param name="window">已加载部署包列表的工作台。</param>
    /// <param name="model">提供当前服务器和包关联的离线模型。</param>
    static void CheckVisitButtons(MainWindow window, MainWindowModel model)
    {
        window.UpdateLayout();
        var list = Descendants(window).OfType<Ui.ListView>().Single(item => item.ItemsSource == model.PackageRows);
        var linked = (SolidColorBrush)list.FindResource("SubtleFillColorSecondaryBrush");
        var selected = (SolidColorBrush)list.FindResource("SubtleFillColorTertiaryBrush");
        foreach (var package in model.PackageRows)
        {
            var row = (System.Windows.Controls.ListViewItem)list.ItemContainerGenerator.ContainerFromItem(package);
            bool assigned = model.Current?.PackageIds.Contains(package.Package.Id) == true;
            var buttons = Descendants(row).OfType<Ui.Button>().ToArray();
            var more = buttons.Single(button => button.Command == model.PackageMenuCommand);
            if (buttons.Length != 3 || !more.IsVisible || more.CommandParameter != package ||
                more.Content is not MaterialDesignThemes.Wpf.PackIcon { Kind: MaterialDesignThemes.Wpf.PackIconKind.DotsHorizontal } ||
                !buttons.Any(button => button.Command == model.ActivatePackageCommand) ||
                !buttons.Any(button => button.Command == model.RelocatePackageCommand))
                throw new InvalidOperationException("Package row must keep only its name, source warning and more actions");
            var flyout = Descendants(row).OfType<Ui.Flyout>().Single();
            var visit = Descendants((FrameworkElement)flyout.Content).OfType<Ui.Button>().Single(item => item.Command == model.VisitPackageCommand);
            if (visit.CommandParameter != package || visit.Visibility != (assigned ? Visibility.Visible : Visibility.Collapsed))
                throw new InvalidOperationException("Package visit action does not match the current server");
            bool focused = ReferenceEquals(model.SelectedPackageRow, package);
            CheckSelectionMarker(row, "PackageSelection");
            var expected = focused ? selected.Color : assigned ? linked.Color : Colors.Transparent;
            if (assigned != package.Selected || row.IsSelected != focused ||
                (row.Background as SolidColorBrush)?.Color != expected)
                throw new InvalidOperationException($"Package assignment or selection mismatch: {package.Package.Name}");
        }
    }

    /// <summary>通过省略号打开实际菜单，核对目标、操作、主题以及未激活的服务。</summary>
    /// <param name="list">工作台部署包列表。</param>
    /// <param name="model">离线工作台模型。</param>
    /// <param name="package">应选中但不激活的包。</param>
    /// <param name="command">即将验证的菜单操作。</param>
    /// <returns>弹层内属于该行的真实按钮。</returns>
    static async Task<Ui.Button> OpenPackageMenuAsync(Ui.ListView list, MainWindowModel model, PackageChoice package, ICommand command)
    {
        var server = model.Current;
        var active = model.ActiveChoice;
        var row = (FrameworkElement)list.ItemContainerGenerator.ContainerFromItem(package);
        var more = Descendants(row).OfType<Ui.Button>().Single(item => item.Command == model.PackageMenuCommand);
        more.Focus();
        var peer = new System.Windows.Automation.Peers.ButtonAutomationPeer(more);
        ((System.Windows.Automation.Provider.IInvokeProvider)peer).Invoke();
        var flyout = Descendants(row).OfType<Ui.Flyout>().Single();
        var popup = await MenuPreviewChecks.FlyoutAsync(flyout);
        if (!flyout.IsOpen || flyout.Content is not FrameworkElement { IsVisible: true } menu ||
            list.SelectedItem != package || !ReferenceEquals(model.Current, server) || model.ActiveChoice != active ||
            model.PackageRows.Count(item => item.MenuOpen) != 1)
            throw new InvalidOperationException("Opening the package menu changed the service or lost the row selection");
        var actions = Descendants(menu).OfType<Ui.Button>().ToArray();
        if (actions.Length != 3 || actions.Any(button => button.CommandParameter != package) ||
            !actions.Select(button => button.Command).ToHashSet().SetEquals([model.EditPackageCommand, model.RemovePackageCommand, model.VisitPackageCommand]) ||
            actions.Any(button => button.IsVisible != (button.Command != model.VisitPackageCommand || package.Selected)))
            throw new InvalidOperationException("Incorrect package menu commands, assignments or parameters");
        CheckSelectionColors(menu);
        more.Command.Execute(more.CommandParameter);
        await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ContextIdle);
        if (!popup.IsOpen || !package.MenuOpen || !menu.IsVisible)
            throw new InvalidOperationException("Repeated package menu request closed the popup");
        Capture((FrameworkElement)popup.Child, package.Selected ? "package-menu.png" : "package-menu-unassigned.png");
        return actions.Single(button => button.Command == command && button.IsVisible && button.IsEnabled);
    }

    /// <summary>用两个共享 Gateway 的演示主机验证列表和访问地址随服务器切换，编辑共享包仍能取到原值。</summary>
    /// <param name="window">离线预览窗口。</param>
    /// <param name="model">已选中第一台演示主机的工作台。</param>
    static void CheckOverrideSelection(MainWindow window, MainWindowModel model)
    {
        var host = model.Current ?? throw new InvalidOperationException("Missing preview server");
        var gateway = model.PackageRows[1];
        var before = host.PackageOverrides;
        var query = model.Query;
        try
        {
            host.PackageOverrides = before.Add(gateway.Package.Id, new PackageOverride { ListenPort = 9010, Folder = "/srv/gateway" });
            model.Query = "192.168.10.12";
            model.Query = query;
            CheckVisitButtons(window, model);
            if (!ReferenceEquals(model.Current, host) || !gateway.HasOverride || gateway.IsActive ||
                gateway.VisitAddress?.AbsoluteUri != "http://192.168.10.11:9010/" ||
                gateway.EffectivePackage.Settings.Folder != "/srv/gateway" || gateway.Package.Settings.Folder != "/opt/snet/gateway" ||
                !Descendants(window).OfType<TextBlockEx>().Any(text => text.IsVisible && text.Text == gateway.EffectivePackage.Detail))
                throw new InvalidOperationException("Server-specific inactive package label, visit address or folder");
            Capture(window, "package-override.png");
            model.Query = "192.168.10.12";
            CheckVisitButtons(window, model);
            if (gateway.HasOverride || !ReferenceEquals(gateway.EffectivePackage, gateway.Package) ||
                gateway.VisitAddress?.AbsoluteUri != "http://192.168.10.12:7010/")
                throw new InvalidOperationException("Server override leaked to the second host");
        }
        finally
        {
            host.PackageOverrides = before;
            model.Query = query;
        }
    }

    /// <summary>模拟已关联包的本地文件丢失和恢复，检查警告、操作命中区域及原有服务上下文。</summary>
    /// <param name="window">离线工作台，不访问本机文件选择器。</param>
    /// <param name="model">当前演示数据。</param>
    /// <param name="list">已呈现的工作台部署包列表。</param>
    /// <param name="highlight">用于比对行高及内距的服务器行背景。</param>
    /// <returns>检查完成并恢复演示来源状态的任务。</returns>
    static async Task CheckSourceWarningAsync(MainWindow window, MainWindowModel model, Ui.ListView list, System.Windows.Controls.Border highlight)
    {
        var package = model.PackageRows[1];
        var server = model.Current;
        var active = model.ActiveChoice;
        var row = (FrameworkElement)list.ItemContainerGenerator.ContainerFromItem(package);
        var actions = Descendants(row).OfType<Ui.Button>().ToArray();
        var warning = actions.Single(button => button.Command == model.RelocatePackageCommand);
        var title = actions.Single(button => button.Command == model.ActivatePackageCommand);
        double width = title.ActualWidth;
        if (warning.Visibility != Visibility.Collapsed || !package.Selected || package.IsActive)
            throw new InvalidOperationException("Unexpected initial package warning or assignment");
        try
        {
            package.SourceProblem = App.Translate("ProjectOrZIPMissing");
            await window.Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            window.UpdateLayout();
            if (!warning.IsVisible || !warning.IsEnabled || warning.CommandParameter != package ||
                warning.Content is not MaterialDesignThemes.Wpf.PackIcon { Kind: MaterialDesignThemes.Wpf.PackIconKind.AlertCircleOutline } ||
                warning.ToolTip is not string tip || tip != package.SourceProblemTip || !tip.Contains(package.SourceProblem) ||
                Math.Abs(width - title.ActualWidth - warning.ActualWidth) > 1)
                throw new InvalidOperationException("Missing source warning, tooltip or action");
            CheckSelectionColors(row);
            CheckPackageRow(row, highlight);
            var peer = new System.Windows.Automation.Peers.ButtonAutomationPeer(warning);
            ((System.Windows.Automation.Provider.IInvokeProvider)peer).Invoke();
            await window.Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            if (list.SelectedItem != package || !ReferenceEquals(model.Current, server) || model.ActiveChoice != active || !package.Selected)
                throw new InvalidOperationException("Locating a package changed its server assignment or active service");
            CheckVisitButtons(window, model);
            Capture(window, "package-source-missing.png");
        }
        finally
        {
            package.SourceProblem = "";
            await window.Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            window.UpdateLayout();
        }
        if (warning.Visibility != Visibility.Collapsed || Math.Abs(width - title.ActualWidth) > 1)
            throw new InvalidOperationException("Restored source did not reclaim warning space");
    }

    /// <summary>在选中并聚焦部署包后核对列表文字，防止按钮状态覆盖主题前景色。</summary>
    /// <param name="window">演示窗口。</param>
    /// <param name="model">当前演示包的绑定源。</param>
    /// <returns>聚焦及前景色检查任务。</returns>
    static async Task CheckSelectionAsync(MainWindow window, MainWindowModel model)
    {
        var list = Descendants(window).OfType<Ui.ListView>().First(item => item.ItemsSource == model.PackageRows);
        list.SelectedIndex = 0;
        var button = Descendants(list).OfType<Ui.Button>().First(item => item.Command == model.ActivatePackageCommand);
        button.Focus();
        await Task.Delay(180);
        var row = (FrameworkElement)list.ItemContainerGenerator.ContainerFromIndex(0);
        var servers = Descendants(window).OfType<Workbench>().Single().ServerPane.Servers;
        var selectedServer = (FrameworkElement)servers.ItemContainerGenerator.ContainerFromItem(servers.SelectedItem);
        var highlight = Descendants(selectedServer).OfType<System.Windows.Controls.Border>().Single(item => item.Name == "RowSurface");
        foreach (var package in model.PackageRows)
            CheckPackageRow((FrameworkElement)list.ItemContainerGenerator.ContainerFromItem(package), highlight);
        CheckServerIcon(window);
        var title = Descendants(button).OfType<TextBlockEx>().Single(text => text.Text == model.PackageRows[0].Package.Name);
        var expected = (SolidColorBrush)window.FindResource("TextFillColorPrimaryBrush");
        // 模拟按钮交互时前景色改变，名称仍应从主题取色。
        button.Foreground = expected.Color.R > 128 ? Brushes.Black : Brushes.White;
        try
        {
            await Task.Delay(50);
            if ((title.Foreground as SolidColorBrush)?.Color != expected.Color)
                throw new InvalidOperationException($"Package name inherited {title.Foreground}, expected {expected}");
        }
        finally
        {
            button.ClearValue(System.Windows.Controls.Control.ForegroundProperty);
        }
        CheckSelectionColors(window);
        Capture(window, "selected.png");
        CheckVisitButtons(window, model);
        var server = model.Current;
        var gateway = model.PackageRows[1];
        var visit = await OpenPackageMenuAsync(list, model, gateway, model.VisitPackageCommand);
        if (!visit.IsEnabled || !visit.IsVisible || visit.ToolTip is not string hint || !hint.Contains("http://192.168.10.11:7010/") ||
            model.PackageRows[0].VisitAddress?.AbsoluteUri != "http://192.168.10.11:7000/" || model.VisitPackageCommand.CanExecute(model.PackageRows[2]))
            throw new InvalidOperationException("Incorrect per-package browser action");
        visit.Focus();
        var peer = new System.Windows.Automation.Peers.ButtonAutomationPeer(visit);
        ((System.Windows.Automation.Provider.IInvokeProvider)peer).Invoke();
        await window.Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        if (gateway.MenuOpen || !ReferenceEquals(model.Current, server) || list.SelectedItem != gateway || model.ActiveChoice != model.PackageRows[0])
            throw new InvalidOperationException("Visit must select Gateway without changing the active Monitor service");
        CheckVisitButtons(window, model);
        Capture(window, "package-row-visit.png");
        var worker = model.PackageRows[2];
        var delete = await OpenPackageMenuAsync(list, model, worker, model.RemovePackageCommand);
        var deletePeer = new System.Windows.Automation.Peers.ButtonAutomationPeer(delete);
        ((System.Windows.Automation.Provider.IInvokeProvider)deletePeer).Invoke();
        await window.Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        if (worker.MenuOpen || list.SelectedItem != worker || worker.Selected || worker.IsActive || !ReferenceEquals(model.Current, server) ||
            model.ActiveChoice != model.PackageRows[0] || model.PackageCount != 3)
            throw new InvalidOperationException("A read-only delete must select the unassigned row without assigning or activating it");
        CheckVisitButtons(window, model);
        Capture(window, "package-row-delete.png");
        await CheckSourceWarningAsync(window, model, list, highlight);
        model.ActivatePackageCommand.Execute(model.PackageRows[0]);
        if (list.SelectedIndex != 0 || !ReferenceEquals(model.Current, server))
            throw new InvalidOperationException("Clicking the active service did not restore its row selection");
    }

    /// <summary>等待输入框的延迟绑定和结果列表都更新，避免慢速渲染时抢先断言。</summary>
    /// <param name="search">真实的服务器搜索控件。</param>
    /// <param name="model">工作台视图模型。</param>
    /// <param name="query">本次输入的查询内容。</param>
    /// <param name="expected">匹配的目标数量。</param>
    /// <returns>搜索输入与结果均生效的验证任务。</returns>
    static async Task CheckSearchAsync(TextBoxEx search, MainWindowModel model, string query, int expected)
    {
        search.SetCurrentValue(System.Windows.Controls.TextBox.TextProperty, query);
        var deadline = System.Diagnostics.Stopwatch.StartNew();
        while (model.Query != query || model.Rows.Count != expected)
        {
            if (deadline.Elapsed > TimeSpan.FromSeconds(8))
                throw new InvalidOperationException($"Search '{query}': received '{model.Query}', {model.Rows.Count}/{expected} rows");
            await Task.Delay(80);
        }
    }

    /// <summary>串联真实部署包切换命令、队列点击和目录联动，未找到位置时必须保留原选择。</summary>
    /// <param name="model">离线主窗口。</param>
    /// <param name="view">文件页实际视图。</param>
    /// <param name="files">首台服务器的文件状态。</param>
    /// <returns>联动交互验证任务。</returns>
    static async Task CheckFileLinksAsync(MainWindowModel model, FilesPanel view, FileBrowserViewModel files)
    {
        var original = files.Queue[0];
        var session = files.Server.SessionId;
        var duplicate = files.Server with { SessionId = Guid.NewGuid(), Name = "Other slot" };
        if (!files.OwnsTransfers(DirectoryHistory.StorePath(duplicate)) || files.Rebind(duplicate) ||
            files.OwnsTransfers(DirectoryHistory.StorePath(duplicate with { Pin = "different-host-key" })))
            throw new InvalidOperationException("Transfer ownership or host identity boundary");
        model.ActivatePackageCommand.Execute(model.PackageRows[2]);
        if (files.Destination != "/opt/snet/monitor/models" || model.Current?.ActivePackageId != model.PackageRows[0].Package.Id)
            throw new InvalidOperationException("Missing package folder changed selection");
        model.ActivatePackageCommand.Execute(model.PackageRows[1]);
        if (model.Files != files || model.Current != files.Server || files.Server.SessionId != session ||
            files.CurrentPath != "/opt/snet/gateway" || files.Queue[0] != original)
            throw new InvalidOperationException("Package folder navigation discarded queue");
        view.UpdateLayout();
        var upload = (System.Windows.Controls.ListViewItem)view.LocalList.ItemContainerGenerator.ContainerFromIndex(1);
        upload.RaiseEvent(new System.Windows.Input.MouseButtonEventArgs(System.Windows.Input.Mouse.PrimaryDevice,
            Environment.TickCount, System.Windows.Input.MouseButton.Left)
        {
            RoutedEvent = UIElement.PreviewMouseLeftButtonUpEvent
        });
        if (files.CurrentPath != "/opt/snet/monitor/config")
            throw new InvalidOperationException("Click did not locate previous upload");
        await files.LocateUploadAsync(original);
        if (files.CurrentPath != "/opt/snet/monitor/config")
            throw new InvalidOperationException("Unsent item changed folder");
        await files.LocateAsync("/opt/snet/absent");
        if (files.CurrentPath != "/opt/snet/monitor/config")
            throw new InvalidOperationException("Missing upload folder changed location");
        model.ActivatePackageCommand.Execute(model.PackageRows[1]);
        if (files.CurrentPath != "/opt/snet/gateway")
            throw new InvalidOperationException("Reselect active package folder");
        model.ActivatePackageCommand.Execute(model.PackageRows[0]);
        if (files.CurrentPath != "/opt/snet/monitor")
            throw new InvalidOperationException("Original package folder");
    }

    /// <summary>从真实列表发送鼠标侧键按下和松开，核对目录历史、队列隔离以及改走新目录后的前进边界。</summary>
    /// <param name="view">已加载目录树和文件列表的文件页。</param>
    /// <param name="files">具有演示目录的当前服务器会话。</param>
    /// <returns>按浏览顺序逐次核对地址栏、当前目录和事件处理结果的任务。</returns>
    static async Task CheckDirectoryMouseAsync(FilesPanel view, FileBrowserViewModel files)
    {
        const string root = "/opt/snet/monitor";
        const string models = root + "/models";
        const string config = root + "/config";
        async Task ClickAsync(FrameworkElement area, MouseButton button, string expected)
        {
            foreach (var routedEvent in new[] { UIElement.PreviewMouseDownEvent, UIElement.PreviewMouseUpEvent })
            {
                var input = new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, button) { RoutedEvent = routedEvent };
                area.RaiseEvent(input);
                await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ContextIdle);
                if (input.Handled != (area != view.LocalList) || files.CurrentPath != expected || files.Address != expected)
                    throw new InvalidOperationException($"{area.Name} {button} {routedEvent.Name} handled={input.Handled}, expected {expected}, got {files.CurrentPath} / {files.Address}");
            }
        }

        await files.BrowseAsync(models);
        await files.BrowseAsync(config);
        await files.BrowseAsync("refresh");
        await files.BrowseAsync(config);
        await files.LocateAsync(root + "/absent");
        await ClickAsync(view.LocalList, MouseButton.XButton1, config);
        await ClickAsync(view.RemoteList, MouseButton.XButton1, models);
        await ClickAsync(view.SideList, MouseButton.XButton1, root);
        await ClickAsync(view.SideList, MouseButton.XButton2, models);
        await ClickAsync(view.RemoteList, MouseButton.XButton2, config);
        await ClickAsync(view.PathBox, MouseButton.XButton1, models);
        await files.BrowseAsync("up");
        await ClickAsync(view.RemoteList, MouseButton.XButton2, root);

        // 部分鼠标驱动向当前控件发送系统浏览命令，仍应沿用刚才的侧键历史。
        NavigationCommands.BrowseBack.Execute(null, view.RemoteList);
        await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ContextIdle);
        if (files.CurrentPath != models || files.Address != models)
            throw new InvalidOperationException("BrowseBack did not follow directory history");
        NavigationCommands.BrowseForward.Execute(null, view.RemoteList);
        await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ContextIdle);
        if (files.CurrentPath != root || files.Address != root)
            throw new InvalidOperationException("BrowseForward did not follow directory history");
    }

    /// <summary>按文字首行实际排版位置检查名称和图标，避免文字控件撑满整行时误判居中。</summary>
    /// <param name="list">传输队列、目录树或远程明细列表。</param>
    static void CheckFileRowAlignment(Ui.ListView list)
    {
        if (!list.IsVisible)
            return;
        var scrollbar = Descendants(list).OfType<System.Windows.Controls.Primitives.ScrollBar>()
            .FirstOrDefault(bar => bar.IsVisible && bar.Orientation == System.Windows.Controls.Orientation.Vertical && bar.Maximum > bar.Minimum);
        foreach (var row in Descendants(list).OfType<System.Windows.Controls.ListViewItem>().Where(item => item.IsVisible))
        {
            string name = row.DataContext switch
            {
                TransferRowViewModel transfer => transfer.Name,
                RemoteEntry entry => entry.Name,
                DirectoryShortcut shortcut => shortcut.Label,
                _ => throw new InvalidOperationException("Unexpected file row")
            };
            var label = Descendants(row).OfType<TextBlockEx>().First(text => text.Text == name);
            var icon = Descendants(row).OfType<MaterialDesignThemes.Wpf.PackIcon>()
                .Where(item => item.IsVisible).MinBy(item => item.TranslatePoint(new Point(), row).X)!;
            var line = label.ContentStart.GetCharacterRect(System.Windows.Documents.LogicalDirection.Forward);
            double textY = label.TranslatePoint(new Point(0, line.Top + line.Height / 2), row).Y;
            double iconY = icon.TranslatePoint(new Point(0, icon.ActualHeight / 2), row).Y;
            if (row.DataContext is TransferRowViewModel or RemoteEntry)
            {
                var actions = Descendants(row).OfType<Ui.Button>().Where(button => button.IsVisible)
                    .OrderByDescending(button => button.TranslatePoint(new Point(), row).X).ToArray();
                int expected = row.DataContext is TransferRowViewModel transferRow &&
                    (transferRow.CanPause || transferRow.Paused || transferRow.Retryable) ? 2 : 1;
                if (actions.Length != expected)
                    throw new InvalidOperationException($"{list.Name}: expected {expected} row actions, got {actions.Length}");
                double edge = row.ActualWidth;
                foreach (var button in actions)
                {
                    var action = new Rect(button.TranslatePoint(new Point(), row), button.RenderSize);
                    if (action.Width < 24 || action.Width != action.Height || Math.Abs(action.Top - 3) > 1 ||
                        Math.Abs(row.ActualHeight - action.Bottom - 3) > 1 || Math.Abs(edge - action.Right - 3) > 1)
                        throw new InvalidOperationException($"{list.Name}: row {row.RenderSize}, action {action}, right edge {edge}");
                    if (scrollbar != null && action.Right > scrollbar.TranslatePoint(new Point(), row).X + 1)
                        throw new InvalidOperationException($"{list.Name}: action overlaps the scrollbar");
                    var point = button.TranslatePoint(new Point(action.Width - 3, action.Height / 2), list);
                    if (button.IsEnabled && point.Y >= 0 && point.Y < list.ActualHeight &&
                        (list.InputHitTest(point) is not DependencyObject hit || (hit != button && !button.IsAncestorOf(hit))))
                        throw new InvalidOperationException($"{list.Name}: action edge is not clickable at {point}");
                    edge = action.Left;
                }
            }
            if (line.IsEmpty || Math.Abs(iconY - textY) > 1 || Math.Abs(iconY - row.ActualHeight / 2) > 1)
                throw new InvalidOperationException($"{list.Name} / {name}: text {textY}, icon {iconY}, height {row.ActualHeight}");
        }
    }

    /// <summary>窄窗口下页签随 Viewbox 等比缩小，容器边距不缩放。按实际可见边界检查间隔和垂直居中。</summary>
    /// <param name="view">完成布局的工作台。</param>
    static void CheckNavigationSpacing(Workbench view)
    {
        var bar = view.NavigationBar;
        var tabs = Descendants(bar).OfType<Ui.Button>().Where(tab => tab.IsVisible).ToArray();
        if (tabs.Length != 7)
            throw new InvalidOperationException($"Visible navigation tabs: {tabs.Length}");
        double previous = 0;
        foreach (var tab in tabs)
        {
            var bounds = tab.TransformToAncestor(bar).TransformBounds(new Rect(tab.RenderSize));
            var scale = bounds.Height / tab.ActualHeight;
            var gap = previous == 0 ? 3 + 3 * scale : 6 * scale;
            if (!(scale > 0 && scale <= 1.001) || Math.Abs(bounds.Left - previous - gap) > 1 ||
                Math.Abs(bounds.Top + bounds.Height / 2 - bar.ActualHeight / 2) > 1 ||
                bounds.Right > bar.ActualWidth || bounds.Top < 5)
                throw new InvalidOperationException($"Workspace tab {tab.CommandParameter}: {bounds}, bar {bar.RenderSize}, scale {scale}");
            previous = bounds.Right;
        }
    }

    /// <summary>比较进度轨道和操作图标的可见外圈，检查两个圆的位置和行尾按钮间隔。</summary>
    /// <param name="row">当前已排版的传输行。</param>
    /// <param name="ring">拥有整行高度悬停范围的进度控件。</param>
    static void CheckProgressIcon(FrameworkElement row, Ui.ProgressRing ring)
    {
        var track = Descendants(ring).OfType<System.Windows.Shapes.Ellipse>().Single();
        var button = Descendants(row).OfType<Ui.Button>().Single(item => item.IsVisible && item.Tag is "pause" or "resume");
        var icon = (MaterialDesignThemes.Wpf.PackIcon)button.Content;
        var center = track.TranslatePoint(new Point(track.ActualWidth / 2, track.ActualHeight / 2), row);
        var other = icon.TranslatePoint(new Point(icon.ActualWidth / 2, icon.ActualHeight / 2), row);
        // Material Design 的播放和暂停圆环在 24 单位的画布上占 20。
        if (Math.Abs(track.ActualWidth - icon.ActualWidth * 20 / 24) > 1 || track.ActualHeight != track.ActualWidth ||
            Math.Abs(center.Y - other.Y) > 1 || Math.Abs(other.X - center.X - 27) > 1)
            throw new InvalidOperationException($"Progress circle {track.RenderSize} at {center}, action {icon.RenderSize} at {other}");
    }

    /// <summary>进度环仅悬停时显示百分比，未开始和完成后不保留进度环。</summary>
    /// <param name="view">已加载的文件页。</param>
    /// <param name="files">只包含演示数据的传输队列。</param>
    /// <param name="small">是否为最小窗口。</param>
    /// <returns>各个传输阶段的排版验证任务。</returns>
    static async Task CheckProgressRingAsync(FilesPanel view, FileBrowserViewModel files, bool small)
    {
        var item = new TransferRowViewModel(@"D:\Publish\Ubuntu2404_x86_64_CUDA128.tar", false, 4L << 30);
        files.Queue.Insert(0, item);
        view.LocalList.ScrollIntoView(item);
        try
        {
            foreach (var percent in new[] { 0, 10, 67, 100 })
            {
                item.Update("running", value: new TransferProgress((4L << 30) * percent / 100, 4L << 30, item.Name));
                await Task.Delay(80);
                view.UpdateLayout();
                var row = (FrameworkElement)view.LocalList.ItemContainerGenerator.ContainerFromItem(item);
                var ring = Descendants(view.LocalList).OfType<Ui.ProgressRing>().Single(control => control.IsVisible);
                var center = new Point(ring.ActualWidth / 2, ring.ActualHeight / 2);
                if (ring.IsIndeterminate || Math.Abs(ring.Progress - percent) > .1 ||
                    ring.ActualWidth != ring.ActualHeight || ring.ActualHeight != row.ActualHeight ||
                    Math.Abs(row.ActualHeight - 30) > 1 || ring.InputHitTest(center) == null ||
                    !Equals(ring.ToolTip, $"{percent}%") || System.Windows.Controls.ToolTipService.GetInitialShowDelay(ring) != 0 ||
                    Descendants(row).OfType<TextBlockEx>().Any(text => text.IsVisible && text.Text == item.Status))
                    throw new InvalidOperationException($"File progress {ring.Progress}, tooltip {ring.ToolTip}, ring {ring.RenderSize}, row {row.RenderSize}");
                CheckProgressIcon(row, ring);
                CheckFileRowAlignment(view.LocalList);
                if (percent == 67)
                    await CheckResumeRowAsync(view, files, item, small);
                if (percent is 10 or 100)
                    Capture(Window.GetWindow(view), $"progress-{percent}{(small ? "-small" : "")}.png");
            }
            item.Update("failed");
            view.UpdateLayout();
            CheckFileRowAlignment(view.LocalList);
            item.Update("done");
            view.UpdateLayout();
            if (Descendants(view.LocalList).OfType<Ui.ProgressRing>().Any(ring => ring.IsVisible))
                throw new InvalidOperationException("Unexpected ring on a completed or queued file");
        }
        finally
        {
            view.QueueMenu.IsOpen = false;
            files.Queue.Remove(item);
            files.Relocalize();
            view.UpdateLayout();
        }
    }

    /// <summary>模拟暂停前后的真实队列行，检查原目标、百分比、可用操作以及离线点击保护。</summary>
    /// <param name="view">主工作台中的文件页。</param>
    /// <param name="files">使用演示数据的队列模型。</param>
    /// <param name="item">已收到百分之六十七进度的测试条目。</param>
    /// <param name="small">是否处于最小窗口尺寸。</param>
    /// <returns>完成行、菜单和底部继续入口的检查。</returns>
    static async Task CheckResumeRowAsync(FilesPanel view, FileBrowserViewModel files, TransferRowViewModel item, bool small)
    {
        const string destination = "/home/deploy/downloads";
        var row = (FrameworkElement)view.LocalList.ItemContainerGenerator.ContainerFromItem(item);
        var pause = Descendants(row).OfType<Ui.Button>().Single(button => Equals(button.Tag, "pause"));
        var resume = Descendants(row).OfType<Ui.Button>().Single(button => Equals(button.Tag, "resume"));
        if (!pause.IsVisible || resume.IsVisible || item.CanSend)
            throw new InvalidOperationException("Unexpected running transfer actions");

        if (!small)
        {
            view.LocalList.SelectedItem = item;
            var key = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(row), Environment.TickCount, Key.Apps)
                { RoutedEvent = Keyboard.PreviewKeyDownEvent };
            row.RaiseEvent(key);
            await MenuPreviewChecks.PopupAsync(view.QueueMenu);
            if (!key.Handled || view.QueueMenu.PlacementTarget != row || !view.PauseItem.IsVisible)
                throw new InvalidOperationException("Queue context key did not target the running transfer row");
        }
        item.MarkPaused(destination, null);
        files.Relocalize();
        view.UpdateLayout();
        if (!small)
        {
            await MenuPreviewChecks.PopupAsync(view.QueueMenu);
            if (!view.PauseItem.IsVisible || view.PauseItem.IsEnabled || view.ResumeItem.IsVisible || view.SendNow.IsVisible)
                throw new InvalidOperationException("Transfer transition replaced a command under the pointer");
            var escape = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(view.QueueMenu.Child), Environment.TickCount, Key.Escape)
                { RoutedEvent = Keyboard.PreviewKeyDownEvent };
            view.QueueMenu.Child.RaiseEvent(escape);
            await MenuPreviewChecks.PopupAsync(view.QueueMenu, false);
            if (!escape.Handled || view.LocalList.SelectedItem != item)
                throw new InvalidOperationException("Escape reached the queue behind its menu");
        }
        var ring = Descendants(row).OfType<Ui.ProgressRing>().Single(control => control.IsVisible);
        if (!Equals(ring.ToolTip, "67%") || ring.ActualHeight != row.ActualHeight ||
            Descendants(row).OfType<TextBlockEx>().Any(text => text.IsVisible && text.Text == item.Status) ||
            Math.Abs(ring.Progress - 67) > .1 || !item.Detail.Contains(destination) ||
            resume.ToolTip is not string hint || !hint.Contains(destination) ||
            pause.IsVisible || !resume.IsVisible || !resume.IsEnabled || !view.ResumeBatch.IsVisible ||
            !view.ResumeBatch.IsEnabled || view.ResumeBatch.Command != files.QueueCommand ||
            !Equals(view.ResumeBatch.CommandParameter, "resume"))
            throw new InvalidOperationException("Paused row lost progress, original destination or resume controls");
        CheckProgressIcon(row, ring);
        CheckFileRowAlignment(view.LocalList);
        Capture(Window.GetWindow(view), small ? "files-paused-small.png" : "files-paused.png");

        resume.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ContextIdle);
        if (files.Message.Length == 0 || !item.Paused || item.RetryDestination != destination || files.Running)
            throw new InvalidOperationException("Resume button bypassed offline preview or changed the transfer");
        await files.ActionCommand.ExecuteAsync("dismiss");
        if (small)
            return;

        view.LocalList.SelectedItem = item;
        view.ShowQueueMenu(view.LocalList);
        await MenuPreviewChecks.PopupAsync(view.QueueMenu);
        if (!view.ResumeItem.IsVisible || !view.ResumeItem.IsEnabled || view.SendNow.IsVisible || view.PauseItem.IsVisible)
            throw new InvalidOperationException("Paused queue menu must offer resume instead of a fresh upload");
        Capture((FrameworkElement)view.QueueMenu.Child, "queue-paused-menu.png");
        var address = files.Address;
        try
        {
            files.Address = "uncommitted";
            await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.DataBind);
            if (resume.IsEnabled || view.ResumeItem.IsEnabled || view.ResumeBatch.IsEnabled)
                throw new InvalidOperationException("Resume actions must honor the file browser's ready state");
        }
        finally { files.Address = address; }
        await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.DataBind);
        view.ResumeItem.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ContextIdle);
        if (view.QueueMenu.IsOpen || files.Message.Length == 0 || !item.Paused || files.Running)
            throw new InvalidOperationException("Resume menu did not dispatch to the paused row");
        await files.ActionCommand.ExecuteAsync("dismiss");
    }

    /// <summary>按渲染位置检查文件页各分隔线是否连续，以及底栏控件是否居中。</summary>
    /// <param name="view">已完成布局的文件页。</param>
    /// <param name="navigation">文件页上方的页签栏。</param>
    static void CheckFilePanelEdges(FilesPanel view, FrameworkElement navigation)
    {
        Rect Bounds(FrameworkElement element) => new(element.TranslatePoint(new Point(), view), element.RenderSize);
        bool FullWidth(Rect bounds) => Math.Abs(bounds.Left) <= 1 && Math.Abs(bounds.Right - view.ActualWidth) <= 1;
        var tabs = Bounds(navigation);
        var bar = Bounds(view.DirectoryBar);
        var footer = Bounds(view.FileFooter);
        if (!FullWidth(tabs) || Math.Abs(tabs.Bottom) > 1 || !FullWidth(bar) || !FullWidth(footer) ||
            Math.Abs(footer.Bottom - view.ActualHeight) > 1 || view.DirectoryBar.BorderThickness != new Thickness(0, 1, 0, 1) ||
            view.FileFooter.BorderThickness.Top != 1)
            throw new InvalidOperationException($"File panel {view.RenderSize}, tabs {tabs}, address {bar}, footer {footer}");

        if (view.DirectoryBranch.IsVisible)
        {
            var branch = Bounds(view.DirectoryBranch);
            if (view.DirectoryBranch.BorderThickness.Right != 1 || Math.Abs(branch.Top - bar.Bottom) > 1 ||
                Math.Abs(branch.Bottom - footer.Top) > 1)
                throw new InvalidOperationException($"Directory divider {branch}, address {bar}, footer {footer}");
            var shortcuts = Bounds(view.ShortcutBar);
            var columns = Bounds(view.DirectoryColumns);
            if (view.ShortcutBar.BorderThickness.Bottom != 1 || Math.Abs(shortcuts.Left) > 1 ||
                Math.Abs(shortcuts.Top - bar.Bottom) > 1 || Math.Abs(shortcuts.Right + 1 - branch.Right) > 1 ||
                (view.DirectoryColumns.IsVisible && (view.DirectoryColumns.BorderThickness.Bottom != 1 ||
                 Math.Abs(columns.Bottom - shortcuts.Bottom) > 1 || Math.Abs(columns.Left - branch.Right) > 1 ||
                 Math.Abs(columns.Right - view.ActualWidth) > 1)))
                throw new InvalidOperationException($"Shortcut divider {shortcuts}, columns {columns}, branch {branch}");
            var buttons = Descendants(view.ShortcutBar).OfType<Ui.Button>().Select(Bounds).ToArray();
            double left = shortcuts.Left;
            foreach (var button in buttons)
            {
                if (Math.Abs(button.Left - left - 3) > 1 || Math.Abs(button.Top - shortcuts.Top - 3) > 1 ||
                    Math.Abs(shortcuts.Bottom - button.Bottom - 4) > 1)
                    throw new InvalidOperationException($"Shortcut {button}, left {left}, header {shortcuts}");
                left = button.Right;
            }
            if (buttons.Length != 4 || Math.Abs(shortcuts.Right - left - 3) > 1)
                throw new InvalidOperationException("Directory shortcut alignment");
            if (view.DirectoryColumns.IsVisible)
            {
                foreach (var header in new[] { view.NameHeader, view.ModifiedHeader })
                {
                    var columnIcon = Bounds(header.Children.OfType<MaterialDesignThemes.Wpf.PackIcon>().Single());
                    var label = Bounds(header.Children.OfType<TextBlockEx>().Single());
                    if (columnIcon.Width == 0 || label.Width == 0 || Math.Abs(label.Left - columnIcon.Right - 8) > 1 ||
                        Math.Abs(columnIcon.Top + columnIcon.Height / 2 - label.Top - label.Height / 2) > 1)
                        throw new InvalidOperationException($"Directory header {header.Name}: icon {columnIcon}, text {label}");
                }
                var modified = Bounds(view.ModifiedHeader);
                foreach (var date in Descendants(view.RemoteList).OfType<TextBlockEx>().Where(text =>
                    text.IsVisible && text.DataContext is RemoteEntry entry && text.Text == entry.Modified.ToString("MM-dd HH:mm")))
                    if (Math.Abs(Bounds(date).Left - modified.Left) > 1)
                        throw new InvalidOperationException($"Date {Bounds(date)} does not align with header {modified}");
            }
            if (view.DropDivider.IsVisible)
            {
                var drop = Bounds(view.DropDivider);
                if (view.DropDivider.BorderThickness.Right != 1 || Math.Abs(drop.Right - branch.Right) > 1 ||
                    Math.Abs(drop.Top - tabs.Bottom) > 1 || Math.Abs(drop.Bottom - bar.Top) > 1)
                    throw new InvalidOperationException($"Drop divider {drop}, directory divider {branch}, tabs {tabs}, address {bar}");
            }
        }

        var stroke = view.FileFooter.BorderThickness;
        var center = (footer.Top + stroke.Top + footer.Bottom - stroke.Bottom) / 2;
        foreach (var control in new FrameworkElement[] { view.Upload, view.Disk, view.TargetLabel, view.TargetFolder, view.TargetIcon, view.UploadIcon })
        {
            var bounds = Bounds(control);
            if (!control.IsVisible || Math.Abs(bounds.Top + bounds.Height / 2 - center) > 1)
                throw new InvalidOperationException($"File footer {control.Name} {bounds}, expected center {center}");
        }
        // 两端图标尺寸不同，分别测量图标中心到相邻边缘的距离，避免按钮热区掩盖过大的留白。
        void CheckInsets(Rect row, Thickness lines, FrameworkElement start, FrameworkElement end)
        {
            var left = Bounds(start);
            var right = Bounds(end);
            var gaps = new[] { left.Left + left.Width / 2 - row.Left, row.Right - right.Right + right.Width / 2,
                right.Top + right.Height / 2 - row.Top - lines.Top, row.Bottom - lines.Bottom - right.Bottom + right.Height / 2 };
            if (!start.IsVisible || !end.IsVisible || gaps.Max() - gaps.Min() > 1)
                throw new InvalidOperationException($"Unequal {start.Name} / {end.Name} insets: {string.Join(", ", gaps)}");
        }
        CheckInsets(footer, stroke, view.TargetIcon, view.UploadIcon);
        var divider = view.DirectoryBar.BorderThickness;
        CheckInsets(bar, divider, view.DirectoryTitle.IsVisible ? view.DirectoryIcon : view.HomeIcon, view.SearchIcon);
        var input = Bounds(view.FilterBox.IsVisible ? view.FilterBox : view.PathBox);
        var top = bar.Top + divider.Top;
        var bottom = bar.Bottom - divider.Bottom;
        if (Math.Abs(bottom - top - (footer.Height - stroke.Top - stroke.Bottom)) > 1 ||
            Math.Abs((input.Top - top) - (bottom - input.Bottom)) > 1 || Math.Abs(input.Height - view.Upload.ActualHeight) > 1)
            throw new InvalidOperationException($"File bar {bar}, input {input}, footer {footer}");

        var queue = Bounds(view.QueueBar);
        var queueLines = view.QueueBar.BorderThickness;
        var queueLeft = view.DropDivider.IsVisible ? Bounds(view.DropDivider).Right : 0;
        var icon = Bounds(view.QueueIcon);
        if (queueLines != new Thickness(0, 0, 0, 1) || Math.Abs(queue.Left - queueLeft) > 1 ||
            Math.Abs(queue.Right - view.ActualWidth) > 1 || Math.Abs(queue.Top - tabs.Bottom) > 1 ||
            Math.Abs(queue.Height - queueLines.Bottom - (bottom - top)) > 1 ||
            Math.Abs(icon.Top + icon.Height / 2 - (queue.Top + queue.Bottom - queueLines.Bottom) / 2) > 1)
            throw new InvalidOperationException($"Transfer bar {queue}, expected left {queueLeft}, tabs {tabs}, address {bar}, icon {icon}");
        CheckInsets(queue, queueLines, view.QueueIcon, view.ClearIcon);
    }

    /// <summary>离线检查目录自动读取、目标选择、右键、文件夹队列和服务器隔离。</summary>
    /// <param name="window">预览窗口。</param>
    /// <param name="model">只含演示数据的工作台。</param>
    /// <param name="small">是否为最小窗口。</param>
    /// <returns>文件页交互回归任务。</returns>
    static async Task CheckFilesAsync(MainWindow window, MainWindowModel model, bool small)
    {
        model.TabCommand.Execute("6");
        await Task.Delay(160);
        await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ContextIdle);
        var view = Descendants(window).OfType<FilesPanel>().Single();
        if (!view.IsVisible || model.Files is not { } files || !files.Ready || !files.CanUpload ||
            files.Entries.Length != 8 || view.AddFolders.Command != files.QueueCommand ||
            !view.AddFolders.IsVisible || view.Upload.Command != files.UploadCommand || !view.DropArea.AllowDrop ||
            view.RemoteList.ActualHeight < 24 || view.LocalList.ActualHeight < 24)
            throw new InvalidOperationException($"File tab loading or layout {view.RenderSize}, {view.RemoteList.RenderSize}, {view.LocalList.RenderSize}");
        view.RemoteList.SelectedItem = files.Entries.Single(entry => entry.Name == "models");
        if (small)
            view.RemoteList.ScrollIntoView(view.RemoteList.SelectedItem);
        await Task.Delay(100);
        if (files.Selected?.IsDirectory != true || files.TargetPath != "/opt/snet/monitor/models")
            throw new InvalidOperationException("File target selection");
        var navigation = Descendants(window).OfType<Workbench>().Single().NavigationBar;
        CheckFilePanelEdges(view, navigation);
        await CheckDiskNavigationAsync(window, view, files, small);
        Capture(window, small ? "files-small.png" : "files.png");
        CheckFileRowAlignment(view.LocalList);
        CheckFileRowAlignment(view.RemoteList);
        CheckFileRowAlignment(view.SideList);
        await CheckProgressRingAsync(view, files, small);
        if (!small)
        {
            view.ShowMenu(view.RemoteList, files.Entries[0]);
            await MenuPreviewChecks.PopupAsync(view.EntryMenu);
            var popup = (FrameworkElement)view.EntryMenu.Child;
            if (!popup.IsVisible || !Descendants(popup).OfType<Ui.Button>().Any(button =>
                Equals(button.CommandParameter, "rename") && button.IsEnabled && button.Command == files.MenuCommand))
                throw new InvalidOperationException("File row menu");
            Capture(popup, "files-menu.png");
            var extract = Descendants(popup).OfType<Ui.Button>().Single(button => Equals(button.CommandParameter, "extract"));
            var install = Descendants(popup).OfType<Ui.Button>().Single(button => Equals(button.CommandParameter, "install"));
            if (extract.IsVisible || install.IsVisible)
                throw new InvalidOperationException("Extraction and installation must be hidden for folders");
            view.EntryMenu.IsOpen = false;
            await MenuPreviewChecks.PopupAsync(view.EntryMenu, false);
            var archive = files.Entries.Single(entry => entry.IsArchive);
            view.ShowMenu(view.RemoteList, archive);
            await MenuPreviewChecks.PopupAsync(view.EntryMenu);
            if (!extract.IsVisible || !extract.IsEnabled || extract.Command != files.MenuCommand || install.IsVisible)
                throw new InvalidOperationException("Missing extraction command");
            Capture(popup, "files-extract-menu.png");
            var originalAddress = files.Address;
            try
            {
                files.Address = "uncommitted";
                await MenuPreviewChecks.PopupAsync(view.EntryMenu);
                if (!view.DownloadItem.IsVisible || view.DownloadItem.IsEnabled || extract.IsEnabled)
                    throw new InvalidOperationException("Unavailable file actions must remain in place but disabled");
            }
            finally { files.Address = originalAddress; }
            view.EntryMenu.IsOpen = false;
            await MenuPreviewChecks.PopupAsync(view.EntryMenu, false);
            var capture = CaptureDialogAsync(window, "files-extract-dialog.png");
            var name = new FileDialogs().PromptName(files.CurrentPath, archive.Name, true);
            await capture;
            if (name != null)
                throw new InvalidOperationException("Dismissed extraction returned a folder");
            if (files.TargetPath != "/opt/snet/monitor/models")
                throw new InvalidOperationException("Context menu changed upload path");
            view.LocalList.SelectedIndex = 1;
            view.ShowQueueMenu(view.LocalList);
            await MenuPreviewChecks.PopupAsync(view.QueueMenu);
            Capture((FrameworkElement)view.QueueMenu.Child, "queue-menu.png");
            view.QueueMenu.IsOpen = false;
            await MenuPreviewChecks.PopupAsync(view.QueueMenu, false);
            var second = files.Queue[1];
            await files.QueueActionAsync(second, "top");
            if (files.Queue[0] != second)
                throw new InvalidOperationException("Move queued upload");
            await files.QueueActionAsync(files.Queue[1], "top");
            await CheckFileLinksAsync(model, view, files);
            await CheckDirectoryMouseAsync(view, files);
            files.Selected = files.Entries.Single(entry => entry.Name == "models");
            var sample = Directory.CreateTempSubdirectory("snet-files-");
            var folder = sample.CreateSubdirectory("层级 A");
            var secondFolder = sample.CreateSubdirectory("空目录");
            var local = Path.Combine(sample.FullName, "file.txt");
            try
            {
                await File.WriteAllTextAsync(local, "sample");
                await files.AddAsync([local, folder.FullName, secondFolder.FullName, local]);
                if (files.Queue.Count != 6 || files.Queue[3].Folder || !files.Queue[4].Folder || !files.Queue[5].Folder)
                    throw new InvalidOperationException("Mixed file and folder selection or deduplication");
                var retry = files.Queue[4];
                retry.Begin(files.Destination);
                retry.Update("failed");
                files.Selected = null;
                if (!retry.Retryable || retry.RetryDestination != "/opt/snet/monitor/models")
                    throw new InvalidOperationException("Retry lost original folder");
                files.RememberUpload(retry, "/opt/snet/monitor", new TransferResult(0, 2, ""));
                if (retry.HasLocation)
                    throw new InvalidOperationException("Skipped transfer created a history entry");
                files.RememberUpload(retry, "/opt/snet/monitor", new TransferResult(0, 0, ""));
                if (retry.UploadedDirectory != "/opt/snet/monitor/层级 A")
                    throw new InvalidOperationException("Empty folder upload lost top-level name");
                foreach (var row in files.Queue.Skip(3).ToArray())
                    await files.RemoveCommand.ExecuteAsync(row);
                if (files.Queue.Count != 3 || !File.Exists(local) || !folder.Exists || !secondFolder.Exists)
                    throw new InvalidOperationException("Removing queue entries changed local sources");
            }
            finally
            {
                File.Delete(local);
                folder.Delete();
                secondFolder.Delete();
                sample.Delete();
            }
            files.QueueCommand.Execute("verify");
            model.SelectedRow = model.Rows[1];
            if (model.Files is not { } other || other == files || other.Verify || files.Ready ||
                files.DiskRows.Length != 0 || files.ShowDetail || other.DiskRows.Length == 0)
                throw new InvalidOperationException("Stale server file context");
            var initial = other.CurrentPath;
            await other.BrowseAsync("back");
            if (other.CurrentPath != initial)
                throw new InvalidOperationException("New server inherited directory history");
            await other.BrowseAsync("/var/log");
            model.SelectedRow = model.Rows[0];
            if (model.Files != files || !files.Verify)
                throw new InvalidOperationException("Lost original server file context");
            await files.BrowseAsync("back");
            if (files.CurrentPath != "/opt/snet/monitor/models")
                throw new InvalidOperationException("Lost directory history when switching servers");
            await files.BrowseAsync("forward");
            files.QueueCommand.Execute("verify");
        }
        files.Query = "model";
        if (files.Entries.Length != 1 || files.TargetPath != files.CurrentPath)
            throw new InvalidOperationException("Hidden upload selection");
        files.Selected = files.Entries[0];
        await files.BrowseAsync("open");
        if (files.CurrentPath != "/opt/snet/monitor/models" || files.Entries.Length != 2)
            throw new InvalidOperationException("Open folder");
        await files.BrowseAsync("up");
        files.Address = "relative";
        if (files.CanUpload)
            throw new InvalidOperationException("Unconfirmed upload path");
        await files.BrowseAsync("go");
        if (files.Message.Length == 0 || files.CurrentPath != "/opt/snet/monitor")
            throw new InvalidOperationException("Invalid path changed listing");
        await files.BrowseAsync("refresh");
        await files.BrowseAsync("star");
        if (!files.Starred)
            throw new InvalidOperationException("Favorite folder");
        if (view.ShortcutBar.IsVisible)
        {
            var groups = Descendants(view.ShortcutBar).OfType<Ui.Button>().ToArray();
            foreach (var group in new[] { "stars", "recent", "tree", "disks" })
            {
                var button = groups.Single(item => Equals(item.CommandParameter, group));
                if (button.Command != files.BrowseCommand || !button.IsEnabled)
                    throw new InvalidOperationException("Directory shortcut unavailable: " + group);
                await files.BrowseCommand.ExecuteAsync(group);
                view.UpdateLayout();
                if (files.Group != group || files.CurrentPath != "/opt/snet/monitor")
                    throw new InvalidOperationException("Switching shortcuts changed the directory: " + group);
                if (group == "tree")
                    CheckFileRowAlignment(view.SideList);
            }
        }
        await files.BrowseAsync("star");
        if (files.Entries.Any(item => item.Name.StartsWith('.')))
            throw new InvalidOperationException("Unexpected dotfile in directory listing");
        var addressHeight = view.DirectoryBar.ActualHeight;
        view.SearchToggle.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        view.UpdateLayout();
        if (!view.FilterBox.IsVisible || view.PathBox.IsVisible || view.DirectoryBar.ActualHeight != addressHeight)
            throw new InvalidOperationException("Switching to file search changed the address bar layout");
        CheckFilePanelEdges(view, navigation);
        view.SearchToggle.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        view.UpdateLayout();
        if (!view.PathBox.IsVisible || view.FilterBox.IsVisible || view.DirectoryBar.ActualHeight != addressHeight)
            throw new InvalidOperationException("Restoring the directory path changed the address bar layout");
        await files.UploadCommand.ExecuteAsync(null);
        if (files.Message.Length == 0 || files.Queue.Any(row => row.State != "waiting"))
            throw new InvalidOperationException("Preview attempted an upload");
        await files.ActionCommand.ExecuteAsync("dismiss");
        var queued = files.Queue.ToArray();
        var selection = view.LocalList.SelectedItem;
        try
        {
            files.Queue.Clear();
            files.Relocalize();
            await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ContextIdle);
            view.UpdateLayout();
            if (view.LocalList.HasItems || files.CanUpload || view.Upload.IsEnabled)
                throw new InvalidOperationException("Empty transfer queue still has items or permits upload");
            var hint = view.EmptyQueueHint;
            var center = hint.TranslatePoint(new Point(hint.ActualWidth / 2, hint.ActualHeight / 2), view.LocalList);
            if (!hint.IsVisible || hint.IsHitTestVisible || hint.TextAlignment != TextAlignment.Center ||
                Math.Abs(center.X - view.LocalList.ActualWidth / 2) > 1 || Math.Abs(center.Y - view.LocalList.ActualHeight / 2) > 1)
                throw new InvalidOperationException($"Empty queue hint center {center}, list size {view.LocalList.RenderSize}");
            CheckFilePanelEdges(view, navigation);
            Capture(window, small ? "files-empty-small.png" : "files-empty.png");
        }
        finally
        {
            foreach (var item in queued)
                files.Queue.Add(item);
            files.Relocalize();
            view.LocalList.SelectedItem = selection;
            view.UpdateLayout();
        }
        if (view.EmptyQueueHint.IsVisible)
            throw new InvalidOperationException("Queue hint remained visible after restoring queued files");
        await CheckInstallAsync(window, model, view, files, small);
    }

    /// <summary>演示模式下核对安装菜单、命令草稿、权限切换和重连清理，不执行安装器。</summary>
    /// <param name="window">预览窗口。</param>
    /// <param name="model">离线工作台。</param>
    /// <param name="view">已打开的文件页。</param>
    /// <param name="files">本次读取的文件列表。</param>
    /// <param name="small">是否为最小窗口。</param>
    /// <returns>菜单与命令台检查完成任务。</returns>
    static async Task CheckInstallAsync(MainWindow window, MainWindowModel model, FilesPanel view, FileBrowserViewModel files, bool small)
    {
        var entry = files.Entries.Single(item => item.IsInstaller);
        files.MenuEntry = entry with { };
        await files.MenuCommand.ExecuteAsync("install");
        if (model.Files != files || model.Terminal != null)
            throw new InvalidOperationException("Stale installer item opened a shell");
        view.ShowMenu(view.RemoteList, entry);
        await MenuPreviewChecks.PopupAsync(view.EntryMenu);
        var popup = (FrameworkElement)view.EntryMenu.Child;
        popup.UpdateLayout();
        var install = Descendants(popup).OfType<Ui.Button>().Single(button => Equals(button.CommandParameter, "install"));
        var admin = Descendants(popup).OfType<Ui.Button>().Single(button => Equals(button.CommandParameter, "install-admin"));
        if (!install.IsVisible || !install.IsEnabled || install.Command != files.MenuCommand ||
            !admin.IsVisible || !admin.IsEnabled || admin.Command != files.MenuCommand)
            throw new InvalidOperationException($"Installer action unavailable: open={view.EntryMenu.IsOpen}, ready={files.Ready}, " +
                $"install={install.IsVisible}/{install.IsEnabled}, admin={admin.IsVisible}/{admin.IsEnabled}");
        if (!small) Capture(popup, "files-install-menu.png");
        view.EntryMenu.IsOpen = false;
        await files.MenuCommand.ExecuteAsync(small ? "install-admin" : "install");
        await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ContextIdle);
        window.UpdateLayout();
        var panel = Descendants(window).OfType<Workbench>().Single().TerminalPane;
        if (model.Terminal is not { Installer: { } plan } shell || model.Files != null || !panel.InstallBar.IsVisible ||
            !panel.InstallAdmin.IsVisible || shell.Input != (small ? plan.AdminCommand : plan.Command) || !shell.Input.Contains(entry.Name) ||
            panel.TerminalInput.Text != shell.Input || shell.Output.Contains(entry.Name) || shell.InstallAsAdmin != small ||
            panel.InstallAdmin.IsChecked != small || shell.InstallPreview != shell.Input || panel.TerminalInput.HorizontalOffset > 1)
            throw new InvalidOperationException($"Install draft: tab {model.Tab}, source {ReferenceEquals(files.MenuEntry, entry)}, " +
                $"bar {panel.InstallBar.IsVisible}, toggle {panel.InstallAdmin.IsVisible}, input {model.Terminal?.Input.Length}, " +
                $"command {model.Terminal?.Installer?.Command.Length}, text {panel.TerminalInput.Text.Length}, message {files.Message}");
        Capture(window, small ? "files-install-small.png" : "files-install.png");
        panel.InstallAdmin.IsChecked = false;
        await shell.SendCommand.ExecuteAsync(null);
        shell.ApplyOutput("ERROR: You need to run the installer as superuser (root account).\nuser@ubuntu:$ ", 1);
        window.UpdateLayout();
        if (!panel.RetryInstallBar.IsVisible || panel.InstallBar.IsVisible || !panel.RetryInstallButton.IsEnabled ||
            panel.RetryInstallButton.Command != shell.RetryInstallCommand || shell.Input.Length != 0)
            throw new InvalidOperationException("Expected a manual sudo retry, without sending or prefilling a command");
        if (!small) Capture(window, "files-install-retry.png");
        panel.RetryInstallButton.Command.Execute(null);
        window.UpdateLayout();
        if (!shell.InstallAsAdmin || !panel.InstallBar.IsVisible || panel.RetryInstallBar.IsVisible ||
            shell.Input != plan.AdminCommand || shell.Output.Contains(entry.Name))
            throw new InvalidOperationException("Retry should stage the original file with sudo exactly once");
        panel.InstallAdmin.IsChecked = false;
        panel.InstallAdmin.IsChecked = true;
        if (!shell.InstallAsAdmin || shell.Input != plan.AdminCommand || shell.Output.Contains(entry.Name))
            throw new InvalidOperationException("Installer privilege toggle must only change the draft");
        shell.Input = "pwd";
        if (shell.Installer != null || shell.Input != "pwd" || shell.InstallPreview != "")
            throw new InvalidOperationException("Manual editing retained the installer action");
        shell.Input = "";
        shell.PrepareInstall(plan);
        await shell.ReconnectCommand.ExecuteAsync(null);
        window.UpdateLayout();
        if (shell.Installer != null || shell.Input != "" || panel.InstallBar.IsVisible || shell.Output.Contains(entry.Name))
            throw new InvalidOperationException("Reconnect restored an install command");
    }

    /// <summary>以页签和服务器详情内容边界为基准，检查设置与命令台的实际分隔线。</summary>
    /// <param name="view">已切换到设置或命令台的工作台。</param>
    static void CheckServerToolEdges(Workbench view)
    {
        Rect Bounds(FrameworkElement element) => new(element.TranslatePoint(new Point(), view), element.RenderSize);
        var tabs = Bounds(view.NavigationBar);
        var network = view.NetworkPane;
        if (network.IsVisible)
        {
            var area = Bounds((FrameworkElement)view.ServerDetails.Content);
            var divider = Bounds(network.AdapterDivider);
            if (!network.AdapterDivider.IsVisible || divider.Width != 1 || Math.Abs(divider.Top - tabs.Bottom) > 1 ||
                Math.Abs(divider.Bottom - area.Bottom) > 1)
                throw new InvalidOperationException($"Adapter divider {divider}, tabs {tabs}, details {area}");
            foreach (var line in new[] { network.AdapterHeaderLine, network.AddressHeaderLine })
            {
                var bounds = Bounds(line);
                if (!line.IsVisible || bounds.Height != 1 || Math.Abs(bounds.Left - divider.Right) > 1 ||
                    Math.Abs(bounds.Right - tabs.Right) > 1)
                    throw new InvalidOperationException($"{line.Name} {bounds}, adapter divider {divider}, tabs {tabs}, viewport {network.DetailsScroller.ViewportWidth}");
            }
            foreach (var section in new[] { network.AdapterBar, network.AddressBar })
            {
                var bounds = Bounds(section);
                var sidebar = section == network.AdapterBar;
                var top = sidebar ? tabs.Bottom : Bounds(network.AddressHeaderLine).Bottom;
                if (!section.IsVisible || bounds.Height != 44 || section.BorderBrush == null ||
                    section.BorderThickness != new Thickness(0, 0, 0, 1) || section.Padding != new Thickness(12, 0, 5, 0) ||
                    Math.Abs(bounds.Left - (sidebar ? tabs.Left : divider.Right)) > 1 ||
                    Math.Abs(bounds.Right - (sidebar ? divider.Left : tabs.Right)) > 1 || Math.Abs(bounds.Top - top) > 1)
                    throw new InvalidOperationException($"{section.Name} {bounds}, top {top}, divider {divider}, tabs {tabs}");
                var action = Descendants(section).OfType<Ui.Button>().Single();
                if (action.IsVisible && (Math.Abs(bounds.Right - Bounds(action).Right - 5) > 1 ||
                    Math.Abs(Bounds(action).Top - bounds.Top - 5) > 1 || action.RenderSize != new Size(34, 34)))
                    throw new InvalidOperationException($"{section.Name} {bounds}, action {Bounds(action)}");
            }
            if (System.Windows.Controls.Grid.GetRow(network.MacAddress) == 0 && network.DetailsScroller.VerticalOffset == 0 &&
                Math.Abs(Bounds(network.AdapterBar).Bottom - Bounds(network.AdapterHeaderLine).Bottom) > 1)
                throw new InvalidOperationException("Adapter list and single-line detail titles must share a baseline");
            return;
        }

        var header = view.TerminalPane.TerminalBar;
        var bar = Bounds(header);
        if (!header.IsVisible || header.BorderThickness != new Thickness(0, 0, 0, 1) || bar.Height != 35 ||
            Math.Abs(bar.Top - tabs.Bottom) > 1 || Math.Abs(bar.Left - tabs.Left) > 1 || Math.Abs(bar.Right - tabs.Right) > 1)
            throw new InvalidOperationException($"Terminal header {bar}, tabs {tabs}");
    }

    /// <summary>普通命令和密码发送按钮均与输出区右边缘对齐，上下留白相同。</summary>
    /// <param name="panel">可见的命令台。</param>
    /// <param name="button">当前模式的发送按钮。</param>
    static void CheckTerminalButton(TerminalPanel panel, Ui.Button button)
    {
        var bounds = new Rect(button.TranslatePoint(new Point(), panel), button.RenderSize);
        if (!button.IsVisible || Math.Abs(panel.ActualWidth - bounds.Right - 8) > 1 ||
            Math.Abs(panel.ActualHeight - bounds.Bottom - 8) > 1 || Math.Abs(panel.ActualHeight - bounds.Top - 42) > 1)
            throw new InvalidOperationException($"{button.Name} {bounds}, terminal {panel.RenderSize}");
    }

    /// <summary>以模拟提示验证实际掩码控件、回车与按钮提交及离开提示时的输入清理。</summary>
    /// <param name="window">用于检查大小窗口布局的离线窗口。</param>
    /// <param name="panel">真实命令台控件。</param>
    /// <param name="shell">离线会话，不连接远端。</param>
    /// <param name="small">是否使用最小窗口。</param>
    /// <returns>完成掩码与键盘交互检查的任务。</returns>
    static async Task CheckSudoInputAsync(MainWindow window, TerminalPanel panel, TerminalViewModel shell, bool small)
    {
        const string sample = "sample-only";
        CheckTerminalButton(panel, panel.SendButton);
        var input = panel.SudoInput;
        shell.ApplyOutput(shell.Output + "sudo -v\n" + App.Translate("SudoAuthenticatePassword"));
        await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ContextIdle);
        if (!input.IsVisible || input.Password.Length != 0 || panel.TerminalInput.IsVisible || panel.PreviousButton.IsVisible ||
            input.ActualWidth < 150 || input.IsUndoEnabled || input.RevealButtonEnabled)
            throw new InvalidOperationException("Masked sudo input layout");
        CheckTerminalButton(panel, panel.SubmitPasswordButton);
        input.SelectedText = sample;
        if (input.Password != sample || input.Text.Contains(sample) || shell.Input.Length != 0)
            throw new InvalidOperationException($"Password must stay in the masked control (active={window.IsActive}, focused={input.IsKeyboardFocusWithin}, masked={input.Password == sample}, exposed={input.Text.Contains(sample)}, empty={shell.Input.Length == 0})");
        Capture(window, small ? "terminal-sudo-small.png" : "terminal-sudo.png");
        if (window.IsActive && !input.IsKeyboardFocusWithin)
            throw new InvalidOperationException($"Sudo focus moved to {(Keyboard.FocusedElement as FrameworkElement)?.Name}, enabled={input.IsEnabled}, focusable={input.Focusable}, notice={panel.InputNotice.IsVisible}");
        var key = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(input), Environment.TickCount, Key.Enter)
            { RoutedEvent = Keyboard.PreviewKeyDownEvent };
        input.RaiseEvent(key);
        await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ContextIdle);
        if (!key.Handled || input.IsVisible || input.Password.Length != 0 || !panel.TerminalInput.IsVisible || shell.Output.Contains(sample))
            throw new InvalidOperationException($"Masked Enter handled={key.Handled}, prompt={shell.SudoPrompt}, visible={input.IsVisible}, cleared={input.Password.Length == 0}, command={panel.TerminalInput.IsVisible}");
        shell.ApplyOutput("[sudo] password for deploy: ");
        window.UpdateLayout();
        input.Password = sample;
        panel.SubmitPasswordButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        if (input.Password.Length != 0 || !shell.CanEnterCommand || shell.Output.Contains(sample))
            throw new InvalidOperationException("Masked submit button");
        shell.ApplyOutput("[sudo] password for deploy: ");
        window.UpdateLayout();
        input.Password = sample;
        await shell.InterruptCommand.ExecuteAsync(null);
        window.UpdateLayout();
        if (input.Password.Length != 0 || !shell.CanEnterCommand)
            throw new InvalidOperationException("Masked input on interrupt");
        shell.ApplyOutput("[sudo: authenticate] 密码： ");
        await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ContextIdle);
        input.Password = sample;
        shell.ApplyOutput("sudo: timed out\n$ ");
        await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ContextIdle);
        if (input.Password.Length != 0 || panel.TerminalInput.IsKeyboardFocusWithin || shell.Input.Length != 0)
            throw new InvalidOperationException("Expired sudo prompt returned typing to the command line");
        shell.ApplyOutput("[sudo] password for deploy: ");
        window.UpdateLayout();
        input.Password = sample;
        shell.ClearCommand.Execute(null);
        window.UpdateLayout();
        if (input.Password.Length != 0 || !panel.InputNotice.IsVisible || shell.CanEnterCommand || shell.SudoPrompt)
            throw new InvalidOperationException("Clearing output retained a password prompt");
        await shell.InterruptCommand.ExecuteAsync(null);
    }

    /// <summary>模拟安装器静默下载，在命令尚未结束时检查当前阶段、日志和主机隔离。</summary>
    /// <param name="window">已显示的离线窗口。</param>
    /// <param name="model">当前正在测试连接的工作台。</param>
    /// <returns>进度更新和还原检查。</returns>
    static async Task CheckRuntimeLogAsync(MainWindow window, MainWindowModel model)
    {
        var server = model.Current!;
        var original = model.ConnectionPrompt;
        var view = Descendants(window).OfType<Workbench>().Single();
        string download = App.Translate("DownloadingNETSDK");
        string elapsed = server.Name + " · " + download + App.Translate("Elapsed");
        model.SelectedRow!.Update();
        using var output = new Renci.SshNet.Common.PipeStream();
        using var error = new Renci.SshNet.Common.PipeStream();
        var command = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        output.Write("SNET_INSTALL:script\nSNET_INSTALL:sdk\ndotnet-install: Attempting to download using primary link\n"u8);
        var watch = RuntimeInstallProgress.WatchAsync(
            callback => RuntimeInstallOutput.FollowAsync(command.Task, output, error, callback, CancellationToken.None),
            App.Translate("InstallingDotnetSdk110"),
            stage => model.ReportInstallation(server, stage), CancellationToken.None);
        try
        {
            for (int i = 0; i < 200 && !view.OutputBox.Text.Contains(elapsed); i++)
                await Task.Delay(75);
            if (watch.IsCompleted || !model.ShowingInstallation || model.CanTestConnection ||
                !model.ConnectionPrompt.StartsWith(download) || !view.OutputBox.Text.Contains("[ Install ]") ||
                !view.OutputBox.Text.Contains(elapsed) || !view.OutputBox.Text.Contains(server.Name + " · " + model.ConnectionPrompt))
                throw new InvalidOperationException("Silent SDK install did not update both the prompt and the live log");
            Capture(window, "runtime-install.png");
            var other = model.Rows[0].Server;
            model.ReportInstallation(other, RuntimeInstallOutput.Describe("SNET_INSTALL:apt-update"));
            model.ReportInstallation(other, "");
            if (!model.ConnectionPrompt.StartsWith(download))
                throw new InvalidOperationException("Another installation overwrote the current server's progress");
            var selected = model.SelectedRow;
            model.SelectedRow = model.Rows[0];
            if (model.ShowingInstallation || model.ConnectionPrompt.StartsWith(download))
                throw new InvalidOperationException("An installation followed the selection to an unrelated server");
            model.SelectedRow = selected;
            if (!model.ShowingInstallation || !model.ConnectionPrompt.StartsWith(download))
                throw new InvalidOperationException("Returning to the installing server lost its progress");
        }
        finally
        {
            command.TrySetResult();
            await watch;
            model.ReportInstallation(server, "");
        }
        if (model.ShowingInstallation || model.ConnectionPrompt != original)
            throw new InvalidOperationException("Installation status was not cleared");
    }

    /// <summary>对照图标和文字实际行框的中心，避免模板中控件拉伸导致文字靠上。</summary>
    /// <param name="items">已完成布局的预检或版本列表。</param>
    static void CheckResultLabels(System.Windows.Controls.ItemsControl items)
    {
        var labels = Descendants(items).OfType<TextBlockEx>().Where(item =>
            item.IsVisible && item.Name is "CheckStatus" or "CheckTitle" or "ReleaseLabel").ToArray();
        if (labels.Length != items.Items.Count * (items.ItemsSource is IReadOnlyList<PreflightResult> ? 2 : 1))
            throw new InvalidOperationException($"Missing result labels in {items.Name}");
        foreach (var label in labels)
        {
            var parent = (System.Windows.Controls.Panel)label.Parent;
            var icon = parent.Children.OfType<MaterialDesignThemes.Wpf.PackIcon>().Single();
            var first = label.ContentStart.GetCharacterRect(System.Windows.Documents.LogicalDirection.Forward);
            var last = label.ContentEnd.GetCharacterRect(System.Windows.Documents.LogicalDirection.Backward);
            double textY = label.TranslatePoint(new Point(0, (first.Top + last.Bottom) / 2), parent).Y;
            double iconY = icon.TranslatePoint(new Point(0, icon.ActualHeight / 2), parent).Y;
            if (first.IsEmpty || last.IsEmpty || Math.Abs(textY - iconY) > 1)
                throw new InvalidOperationException($"{label.Name} text center {textY}, icon center {iconY}");
        }
    }

    /// <summary>核对分组后的真实模板、长路径、混合结果以及首次部署不能回滚的状态。</summary>
    /// <param name="window">演示窗口。</param>
    /// <param name="model">离线工作台视图模型。</param>
    /// <param name="small">是否使用最小窗口。</param>
    /// <returns>两个结果页面完成布局和验证的任务。</returns>
    static async Task CheckResultsAsync(MainWindow window, MainWindowModel model, bool small)
    {
        var view = Descendants(window).OfType<Workbench>().Single().ResultPane;
        void CheckBar(System.Windows.Controls.Border bar)
        {
            if (!bar.IsVisible || bar.ActualHeight != 44 || bar.BorderThickness != new Thickness(0, 0, 0, 1) ||
                Math.Abs(bar.ActualWidth - view.ActualWidth) > 1 || bar.Padding != new Thickness(12, 0, 5, 0))
                throw new InvalidOperationException($"Result header spacing: {bar.Name}");
        }

        model.TabCommand.Execute("2");
        var server = model.Current!;
        var original = server.CheckResults;
        try
        {
            const string error = "Permission denied\n/opt/snet/gateway/releases/827d0efe69f043bc8c53ae675493bcb6";
            server.CheckResults =
            [
                new("Monitor", "snet-visualmonitoringplatform.service", false, true, ".NET + ASP.NET Core 11.0",
                    PreflightResult.Verified),
                new("Gateway", "snet-gateway.service", true, true, ".NET 11.0", Error: error)
            ];
            model.Relocalize();
            await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ContextIdle);
            CheckBar(view.PreflightBar);
            CheckSelectionColors(view);
            CheckResultLabels(view.Checks);
            if (view.Checks.Items.Count != 2 || !Descendants(view.Checks).OfType<TextBoxEx>().Any(box =>
                box.IsVisible && box.Text.ReplaceLineEndings("\n") == error) || !model.StatusReport.Contains(error))
                throw new InvalidOperationException("Preflight cards lost the original diagnostic");
            Capture(window, small ? "preflight-mixed-small.png" : "preflight-mixed.png");
            if (small)
            {
                view.ChecksScroll.ScrollToEnd();
                window.UpdateLayout();
                if (view.ChecksScroll.VerticalOffset <= 0 || Math.Abs(view.ChecksScroll.VerticalOffset - view.ChecksScroll.ScrollableHeight) > 1)
                    throw new InvalidOperationException("The last preflight result is unreachable");
                Capture(window, "preflight-error-small.png");
                model.SelectedRow = model.Rows[1];
                model.SelectedRow = model.Rows[0];
                await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ContextIdle);
                if (view.ChecksScroll.VerticalOffset != 0 || view.Checks.Items.Count != 2 || model.StatusReport.Contains(error))
                    throw new InvalidOperationException("Switching hosts retained the previous result or scroll position");
            }
        }
        finally
        {
            server.CheckResults = original;
        }

        model.TabCommand.Execute("4");
        model.ShowReleases("releases/827d0efe69f043bc8c53ae675493bcb6\n1.0.0\n-\n-");
        await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ContextIdle);
        CheckBar(view.ReleasesBar);
        CheckResultLabels(view.Releases);
        var undo = Descendants(view).OfType<Ui.Button>().Single(item => item.Command == model.RollbackCommand);
        if (view.Releases.Items.Count != 2 || undo.IsEnabled || view.Checks.HasItems ||
            !Descendants(view.Releases).OfType<TextBlockEx>().Any(text => text.IsVisible && text.Text == App.Translate("暂无记录")))
            throw new InvalidOperationException("Missing previous release state");
        Capture(window, small ? "history-first-small.png" : "history-first.png");
    }

    /// <summary>通过真实控件检查多网卡编辑、主机隔离与命令台的离线演示交互。</summary>
    /// <param name="window">离线窗口。</param>
    /// <param name="model">含已连接模拟主机的工作台。</param>
    /// <param name="small">是否按最小窗口尺寸验证。</param>
    /// <returns>切换和输入检查完成任务。</returns>
    static async Task CheckServerToolsAsync(MainWindow window, MainWindowModel model, bool small)
    {
        var view = Descendants(window).OfType<Workbench>().Single();
        await CheckResultsAsync(window, model, small);
        await CheckFilesAsync(window, model, small);
        model.TabCommand.Execute("3");
        await Task.Delay(160);
        if (!view.NetworkPane.IsVisible || view.TerminalPane.IsVisible || model.Network is not { } editor ||
            editor.Devices.Length != 5 || !editor.Selected.IsSsh || editor.Selected.Rows[0].Editable ||
            view.NetworkPane.Adapters.SelectedItem != editor.Selected || view.NetworkPane.AddAddress.Command != editor.AddCommand)
            throw new InvalidOperationException("Network tab or SSH address protection");
        CheckServerToolEdges(view);
        if (small)
            Capture(window, "network-small-overview.png");
        var editableRow = editor.Selected.Rows.Single(row => row.Editable);
        var edit = Descendants(view.NetworkPane).OfType<Ui.Button>().Single(button =>
            button.Command == editor.EditCommand && ReferenceEquals(button.CommandParameter, editableRow));
        edit.Command.Execute(edit.CommandParameter);
        if (!editor.Editing || editor.Ip != "192.168.10.31")
            throw new InvalidOperationException("Address row action");
        editor.CancelCommand.Execute(null);
        editor.AddCommand.Execute(null);
        window.UpdateLayout();
        await Task.Delay(110);
        view.NetworkPane.StaticIp.Text = "192.168.10.41";
        model.TabCommand.Execute("3");
        if (editor != model.Network)
            throw new InvalidOperationException("Reselecting Settings discarded the network editor");
        if (view.NetworkPane.StaticIp.ActualWidth < 148 || !view.NetworkPane.StaticIp.IsVisible || editor.Ip != "192.168.10.41" || editor.Prefix != "24")
            throw new InvalidOperationException("Static IP editor binding");
        var form = view.NetworkPane.AddressForm;
        var apply = view.NetworkPane.ApplyAddress;
        var prefix = view.NetworkPane.PrefixInput;
        var corner = apply.TranslatePoint(new Point(apply.ActualWidth, apply.ActualHeight), form);
        var prefixRight = prefix.TranslatePoint(new Point(prefix.ActualWidth, 0), form).X;
        if (Math.Abs(form.ActualWidth - corner.X - 10) > 1 || Math.Abs(form.ActualHeight - corner.Y - 10) > 1 ||
            (System.Windows.Controls.Grid.GetRow(view.NetworkPane.AddressActions) == 2 && Math.Abs(prefixRight - corner.X) > 1))
            throw new InvalidOperationException($"Address editor {form.RenderSize}, apply {corner}, prefix right {prefixRight}");
        Capture(window, small ? "network-small.png" : "network.png");
        view.NetworkPane.Adapters.SelectedIndex = 3;
        window.UpdateLayout();
        if (editor.Editing || editor.Selected.Info.Editable || view.NetworkPane.AddAddress.IsVisible)
            throw new InvalidOperationException("Network read-only selection");
        if (!small)
        {
            model.SelectedRow = model.Rows[1];
            if (model.Network == editor || model.Network?.Snapshot.SshAddress != model.Current!.Host)
                throw new InvalidOperationException("Network host selection");
            model.SelectedRow = model.Rows[0];
        }
        model.TabCommand.Execute("5");
        await Task.Delay(150);
        if (model.Network != null || !view.TerminalPane.IsVisible || view.NetworkPane.IsVisible ||
            model.Terminal is not { Connected: true } shell || view.TerminalPane.SendButton.Command != shell.SendCommand)
            throw new InvalidOperationException("Terminal binding");
        if (!small)
            await MenuFocusChecks.RunAsync(view.TerminalPane);
        CheckServerToolEdges(view);
        foreach (var command in new[] { "pwd", "echo Snet.Deploy" })
        {
            view.TerminalPane.TerminalInput.Text = command;
            await shell.SendCommand.ExecuteAsync(null);
        }
        await Task.Delay(120);
        if (!view.TerminalPane.TerminalOutput.Text.Contains("/home/deploy") || shell.Input.Length > 0)
            throw new InvalidOperationException("Terminal preview output");
        Capture(window, small ? "terminal-small.png" : "terminal.png");
        await TerminalColorChecks.RunAsync(window, view.TerminalPane, shell, small);
        var output = shell.Output;
        shell.Input = "echo pending";
        model.ActivatePackageCommand.Execute(model.PackageRows[1]);
        window.UpdateLayout();
        CheckVisitButtons(window, model);
        if (!model.PackageRows[1].IsActive || model.Terminal != shell || !shell.Connected || !ReferenceEquals(model.Current, shell.Server) ||
            shell.Output != output || view.TerminalPane.TerminalInput.Text != "echo pending")
            throw new InvalidOperationException("Switching packages restarted the terminal or lost the draft");
        shell.PreviousCommand.Execute(null);
        if (shell.Input != "echo Snet.Deploy")
            throw new InvalidOperationException("Switching packages cleared shell history");
        shell.NextCommand.Execute(null);
        var list = Descendants(window).OfType<Ui.ListView>().First(item => item.ItemsSource == model.PackageRows);
        list.SelectedIndex = 0;
        window.UpdateLayout();
        if (!model.PackageRows[0].IsActive || model.Terminal != shell || shell.Input != "echo pending" || shell.Output != output)
            throw new InvalidOperationException("Keyboard package selection discarded terminal state");
        var server = shell.Server;
        if (!ReferenceEquals(model.Current, server) || shell.TryRebind(server with { SessionId = Guid.NewGuid() }) ||
            shell.TryRebind(server with { Host = "other.invalid" }) || shell.TryRebind(server with { Port = 2222 }) ||
            shell.TryRebind(server with { User = "other" }) || shell.TryRebind(server with { Pin = "changed" }) ||
            shell.TryRebind(server with { Key = "changed" }) || shell.TryRebind(server with { Secret = "changed" }) ||
            shell.TryRebind(server with { SudoPassword = "changed" }) || shell.TryRebind(server with { SshVerified = false }) ||
            shell.TryRebind(server with { Approved = !server.Approved }) || !ReferenceEquals(server, shell.Server))
            throw new InvalidOperationException("Terminal accepted a different server identity or changed credentials");
        shell.Input = "";
        await QuickPreviewChecks.RunAsync(window, view.TerminalPane, shell, small);
        await CheckSudoInputAsync(window, view.TerminalPane, shell, small);
        shell.Input = "unsent";
        model.TabCommand.Execute("5");
        if (model.Terminal != shell || shell.Input != "unsent")
            throw new InvalidOperationException("Reselecting Terminal discarded the active shell");
        model.SelectedRow!.MenuCommand.Execute(null);
        if (model.Terminal != shell || shell.Input != "unsent" || !model.SelectedRow.MenuOpen)
            throw new InvalidOperationException("The current server menu reset the terminal or dropped the draft");
        model.SelectedRow.MenuOpen = false;
        if (!small)
        {
            shell.ApplyOutput("[sudo] password for deploy: ");
            window.UpdateLayout();
            view.TerminalPane.SudoInput.Password = "discard-on-switch";
            model.ActivatePackageCommand.Execute(model.PackageRows[1]);
            if (model.Terminal != shell || !shell.SudoPrompt || !ReferenceEquals(model.Current, shell.Server))
                throw new InvalidOperationException("Package selection restarted a waiting terminal");
            model.ActivatePackageCommand.Execute(model.PackageRows[0]);
            model.SelectedRow = model.Rows[1];
            window.UpdateLayout();
            if (model.Terminal == shell || model.Terminal?.Input != "" || view.TerminalPane.TerminalInput.Text != "" ||
                view.TerminalPane.SudoInput.Password.Length != 0 || model.Terminal.Output.Contains("/home/deploy"))
                throw new InvalidOperationException("Terminal host isolation");
            model.SelectedRow = model.Rows[0];
        }
        model.TabCommand.Execute("1");
        if (model.Terminal != null || shell.Connected || shell.Input.Length != 0)
            throw new InvalidOperationException("Terminal cleanup");
    }

    /// <summary>停留在各个页签模拟已验证主机断线，核对绑定立即刷新且不会误伤其他会话。</summary>
    /// <param name="window">已加载的离线工作台。</param>
    /// <param name="model">包含八台演示主机的工作台模型。</param>
    /// <returns>完成逐页断线、重新进入及后台主机隔离检查的任务。</returns>
    static async Task CheckConnectionLossAsync(MainWindow window, MainWindowModel model)
    {
        model.SelectedRow = model.Rows[0];
        model.TabCommand.Execute("5");
        var old = model.Current!;
        var terminal = model.Terminal;
        model.ActivatePackageCommand.Execute(model.PackageRows[1]);
        model.MarkDisconnected(old);
        var background = model.Rows[1];
        model.MarkDisconnected(background.Server);
        if (ReferenceEquals(model.Current, old) || model.Terminal != terminal || terminal?.Connected != true ||
            !model.TerminalVisible || !background.Failure || background.Status != App.Translate("离线") ||
            background.Server.LastDeployment != DeploymentOutcome.Failed || background.CanDeploy)
            throw new InvalidOperationException("A stale or background disconnect affected the active terminal or obscured the offline state");

        var server = model.Current!;
        var history = server.History.ToArray();
        var snapshot = server.Snapshot;
        foreach (var tab in new[] { "5", "6", "3", "4", "2", "0", "1" })
        {
            server.State = TargetState.Connected;
            server.SshVerified = true;
            server.History = [.. history];
            server.Snapshot = snapshot;
            model.SelectedRow!.Update();
            model.TabCommand.Execute(tab);
            if (tab == "1")
                model.ToggleMonitorCommand.Execute(null);
            await Task.Delay(80);
            bool live = tab switch
            {
                "5" => model.Terminal?.Connected == true,
                "6" => model.Files?.DiskRows.Length > 0,
                "3" => model.Network != null,
                "4" => model.CanRestoreRelease,
                "2" => model.PreflightItems.Count > 0,
                "0" => model.InfoVisible && server.Snapshot != null,
                _ => model.CanMonitor && model.MonitorPaused && model.Metrics.Count > 0
            };
            if (!live)
                throw new InvalidOperationException("Expected an active page before disconnect " + tab);
            var row = model.SelectedRow!;
            row.MenuCommand.Execute(null);
            model.MarkDisconnected(server);
            model.MarkDisconnected(server);
            window.UpdateLayout();
            if (server.SshVerified || server.State != TargetState.Offline || server.History.Count != 0 || server.Snapshot != null ||
                model.InfoVisible || model.CanMonitor || model.MonitorPaused || model.Metrics.Count != 0 ||
                model.ReportVisible || server.CheckResults.Count != 0 || model.CanRestoreRelease || model.VersionText.Length != 0 ||
                model.Terminal != null || model.Network != null || model.Files != null || model.Tab.ToString() != tab ||
                row.MenuOpen || row.CanDeploy || !row.Failure || !row.CanTest || !model.CanTestConnection ||
                model.PackageRows.Any(package => model.VisitPackageCommand.CanExecute(package)) ||
                !Descendants(window).OfType<Ui.Button>().Any(button => button.IsVisible && button.Command == model.ConnectDetailsCommand))
                throw new InvalidOperationException("Connection loss left stale UI on tab " + tab);
            if (tab == "6")
            {
                Capture(window, "connection-lost.png");
                var flyout = Descendants(window).OfType<Ui.Flyout>().Single(item => item.DataContext == row);
                await MenuPreviewChecks.FlyoutAsync(flyout, false);
                row.MenuCommand.Execute(null);
                await MenuPreviewChecks.FlyoutAsync(flyout);
                var actions = row.Actions.ToArray();
                foreach (var visibleRow in model.Rows)
                    visibleRow.Update();
                row.MenuCommand.Execute(null);
                await MenuPreviewChecks.FlyoutAsync(flyout);
                if (!row.MenuOpen || !actions.SequenceEqual(row.Actions, ReferenceEqualityComparer.Instance))
                    throw new InvalidOperationException("Refreshing other servers replaced offline menu actions");
                row.MenuOpen = false;
                await MenuPreviewChecks.FlyoutAsync(flyout, false);
            }
        }
    }

    /// <summary>从另一行触发真实按钮，确认列表、详情、关联包和当前页签同时跟随操作目标。</summary>
    /// <param name="servers">已加载的服务器列表。</param>
    /// <param name="model">禁止实际部署及 SSH 登录的预览工作台。</param>
    /// <param name="row">要操作的非选中行。</param>
    /// <param name="command">按钮绑定的本行命令。</param>
    /// <returns>按钮命令及选择绑定更新完成后的任务。</returns>
    static async Task CheckRowActionAsync(Ui.ListView servers, MainWindowModel model, ServerRowViewModel row, ICommand command)
    {
        int tab = model.Tab;
        if (ReferenceEquals(servers.SelectedItem, row))
            throw new InvalidOperationException("The row must not be selected before the action");
        var button = Descendants(servers).OfType<Ui.Button>().Single(item => item.Command == command);
        if (command == row.CancelCommand)
        {
            // 离线演示没有正在执行的真实任务，停止按钮应禁用，仅验证其绑定命令。
            if (button.IsEnabled)
                throw new InvalidOperationException("Cancel must be disabled on an idle server");
            button.Command.Execute(null);
        }
        else
        {
            var peer = new System.Windows.Automation.Peers.ButtonAutomationPeer(button);
            ((System.Windows.Automation.Provider.IInvokeProvider)peer).Invoke();
        }
        await servers.Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ContextIdle);
        foreach (var item in model.Rows)
            if (servers.ItemContainerGenerator.ContainerFromItem(item) is System.Windows.Controls.ListViewItem container)
                CheckSelectionMarker(container, "ServerSelection");
        if (!ReferenceEquals(servers.SelectedItem, row) || !ReferenceEquals(model.SelectedRow, row) ||
            !ReferenceEquals(model.Current, row.Server) || model.Tab != tab ||
            model.PackageRows.Any(item => item.Selected != row.Server.PackageIds.Contains(item.Package.Id) ||
                item.IsActive != (item.Package.Id == row.Server.ActivePackageId)))
            throw new InvalidOperationException("Server action did not select its own row and packages: " + button.ToolTip);
    }

    /// <summary>往返切换语言，核对原有视图、静态资源、命令草稿和选中目标，不用重建视图掩盖失效的绑定。</summary>
    /// <param name="window">离线主窗口。</param>
    /// <param name="model">当前工作台模型。</param>
    /// <param name="workspace">首次载入时保留的工作台实例。</param>
    /// <returns>中英文往返切换的检查任务。</returns>
    static async Task CheckLanguageAsync(MainWindow window, MainWindowModel model, Workbench workspace)
    {
        int tab = model.Tab;
        model.TabCommand.Execute("5");
        await Task.Delay(150);
        if (model.Terminal is not { Connected: true } terminal)
            throw new InvalidOperationException("Terminal must be connected before switching languages");
        terminal.Input = "echo '已连接 {0}'";
        var previous = App.English;
        var host = model.Current;
        var row = model.SelectedRow;
        var package = model.SelectedPackageRow;
        var title = Descendants(workspace.CommandBar).OfType<TextBlockEx>().Single(text => text.Text == App.Translate("批量操作"));
        var output = terminal.Output;
        var history = workspace.OutputBox.Text;
        var scope = model.Project.Key;
        for (int i = 0; i < 2; i++)
        {
            await window.LanguageCommand.ExecuteAsync(null);
            await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            window.UpdateLayout();
            if (App.English != (i == 0 ? !previous : previous) || model.Rows.Count != 8 ||
                title.Text != (App.English ? "Batch actions" : "批量操作") ||
                window.Title != model.Caption || model.Project.Key != scope ||
                !ReferenceEquals(workspace, window.Content) || !ReferenceEquals(model.Current, host) ||
                !ReferenceEquals(model.SelectedRow, row) || !ReferenceEquals(model.SelectedPackageRow, package))
                throw new InvalidOperationException("Language or selection: " + title.Text + " / " + window.Title);
            if (!ReferenceEquals(model.Terminal, terminal) || !terminal.Connected || model.Tab != 5 ||
                terminal.Status != App.Translate("离线演示") || terminal.Output != output ||
                terminal.Input != "echo '已连接 {0}'" || workspace.OutputBox.Text != history)
                throw new InvalidOperationException("Language switch affected the active terminal or historical output: " + terminal.Status);
            Capture(window, i == 0 ? "language-switched.png" : "language-restored.png");
        }
        terminal.Input = "";
        model.TabCommand.Execute(tab.ToString());
    }

    /// <summary>检查真实绑定、窗口载入和属性编辑器，不访问 SSH 或实际配置。</summary>
    /// <param name="window">离线工作台窗口。</param>
    /// <param name="model">仅含演示数据的窗口模型。</param>
    /// <param name="args">决定语言、主题和空数据模式的启动参数。</param>
    /// <param name="compact">主窗口 XAML 定义的最小可用尺寸。</param>
    /// <returns>离线交互回归任务。</returns>
    public static async Task RunAsync(MainWindow window, MainWindowModel model, string[] args, Size compact)
    {
        try
        {
            await Task.Delay(400);
            SkinHandler.SetSkin(args.Contains("--light") ? SkinType.Light : SkinType.Dark);
            await Task.Delay(400);
            VerifyTheme(window);
            Capture(window, "win.png");
            var workspace = Descendants(window).OfType<Workbench>().Single();
            var monitorPanel = workspace.MonitorPanel;
            if (model.PackageRows.Count > 0)
            {
                await CheckServerToolsAsync(window, model, false);
                model.TabCommand.Execute("4");
                await Task.Delay(200);
                CheckHistoryIcon(window, model);
                model.TabCommand.Execute("1");
                await CheckSelectionAsync(window, model);
                var active = model.Current;
                model.ActivatePackageCommand.Execute(model.PackageRows[0]);
                if (!ReferenceEquals(active, model.Current) || !ReferenceEquals(active, model.SelectedRow?.Server) ||
                    model.PackageRows.Count(row => row.IsActive) != 1 || !model.PackageRows[0].IsActive)
                    throw new InvalidOperationException("Repeated activation detached current host");
                model.ToggleMonitorCommand.Execute(null);
                if (!model.MonitorPaused || !monitorPanel.IsVisible || model.Tab != 1 || model.Metrics.Count != 4)
                    throw new InvalidOperationException("Pause lost monitoring data");
                model.ToggleMonitorCommand.Execute(null);
                if (model.MonitorPaused || model.Tab != 1 || model.Metrics.Count != 4)
                    throw new InvalidOperationException("Resume failed");
                model.FilterLogCommand.Execute(null);
                if (!model.Output.Contains("http://192.168.10.11:7010/"))
                    throw new InvalidOperationException("Offline browser action did not use the clicked package");
                if (model.Output.Contains("[ Error ]") || !model.Output.Contains("[ Build ]"))
                    throw new InvalidOperationException("Log filter mixed server sessions");
                model.FilterLogCommand.Execute(null);
                model.FollowLogCommand.Execute(null);
                if (model.Follow || !model.Output.Contains("[ Error ]"))
                    throw new InvalidOperationException("Log pause or reset failed");
                model.FollowLogCommand.Execute(null);
            }
            if (workspace.ProjectPicker.Icon == null || !workspace.ProjectScopeIcon.IsVisible ||
                Math.Abs(workspace.ProjectScopeIcon.TranslatePoint(new Point(0, workspace.ProjectScopeIcon.ActualHeight / 2), workspace.ProjectPicker).Y
                    - workspace.ProjectPicker.ActualHeight / 2) > 1)
                throw new InvalidOperationException("Project icon");
            if (model.AutoCleanBackups || model.BackupRetentionCount != 3 || model.BackupRetentionLimit != 0)
                throw new InvalidOperationException("Backup cleanup defaults");
            await CheckReleaseBoardAsync(window);
            await CheckExportMenuAsync(workspace, model);
            await CheckRolloutAsync(window, model, false);
            var addPackageDialog = CaptureDialogAsync(window, "add-package.png");
            model.AddPackageCommand.Execute(null);
            await addPackageDialog;
            var addServer = Descendants(window).OfType<Ui.Button>().Single(button => button.Name == "AddServer");
            if (!addServer.IsVisible || !addServer.IsEnabled || addServer.Command != model.AddCommand)
                throw new InvalidOperationException("Add server button");
            var addPackage = Descendants(window).OfType<Ui.Button>().Single(button => button.Name == "AddPackage");
            if (addServer.Background?.ToString() != addPackage.Background?.ToString() ||
                addServer.Foreground?.ToString() != addPackage.Foreground?.ToString() ||
                addServer.RenderSize != addPackage.RenderSize)
                throw new InvalidOperationException("List add buttons differ");
            var addDialog = CaptureDialogAsync(window, "add-server.png");
            addServer.Command.Execute(null);
            await addDialog;
            if (args.Contains("--empty"))
            {
                if (!model.FirstRun || model.PackageCount != 0)
                    throw new InvalidOperationException("Empty workspace");
                window.Close();
                return;
            }
            await ServerGroupChecks.RunAsync(window, model);
            await TrayPreviewChecks.RunAsync(window, model);
            await MaintenancePreviewChecks.RunAsync(window, model, workspace);
            // 离线节点也保留了演示历史，未连接时禁止呈现旧数据。
            model.SelectedRow = model.Rows[^1];
            await Task.Delay(150);
            if (monitorPanel.IsVisible || model.Current!.History.Count == 0 || model.Metrics.Count != 0 || !model.CanTestConnection ||
                string.IsNullOrWhiteSpace(model.ConnectionPrompt) || !Descendants(window).OfType<Ui.Button>().Any(item =>
                    item.IsVisible && item.Command == model.ConnectDetailsCommand))
                throw new InvalidOperationException("Disconnected monitor must not display previous readings");
            Capture(window, "disconnected.png");
            model.Current.State = TargetState.Failed;
            model.TabCommand.Execute("1");
            window.UpdateLayout();
            if (monitorPanel.IsVisible || !model.CanTestConnection || model.ConnectionPrompt.Length == 0)
                throw new InvalidOperationException("Failed SSH test must leave only the centered retry prompt");
            Capture(window, "monitor-retry.png");
            model.Current.State = TargetState.Offline;
            foreach (var tab in new[] { "0", "2", "4", "3", "5", "6" })
            {
                model.TabCommand.Execute(tab);
                await Task.Delay(150);
                if (model.Files != null || model.Network != null || model.Terminal != null || model.InfoVisible || model.ReportVisible || model.VersionsVisible || model.VersionText.Length != 0 || !model.CanTestConnection ||
                    !Descendants(window).OfType<Ui.Button>().Any(item => item.IsVisible && item.Command == model.ConnectDetailsCommand) ||
                    Descendants(window).OfType<Ui.Button>().Any(item => item.IsVisible && item.Command == model.RollbackCommand))
                    throw new InvalidOperationException("Offline details exposed " + tab);
                Capture(window, tab switch { "0" => "offline-info.png", "2" => "offline-check.png", "3" => "offline-network.png", "5" => "offline-terminal.png", "6" => "offline-files.png", _ => "offline-versions.png" });
                if (tab == "5")
                {
                    var panel = workspace.TerminalPane;
                    panel.QuickButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                    await Task.Delay(120);
                    if (!panel.QuickPane.IsVisible || panel.PromptMargin.Right < 220 || panel.TerminalInput.IsVisible ||
                        panel.ReconnectButton.IsVisible || model.Terminal != null || !model.CanTestConnection)
                        throw new InvalidOperationException("Offline quick library must not start an SSH session or expose the shell");
                    Capture(window, "quick-offline.png");
                    panel.QuickButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                }
                model.Current.State = TargetState.Connecting;
                model.TabCommand.Execute(tab);
                if (model.CanTestConnection || model.ConnectionPrompt.Length == 0)
                    throw new InvalidOperationException("Duplicate connection action");
                if (tab == "0")
                    await CheckRuntimeLogAsync(window, model);
                model.Current.State = TargetState.Offline;
                model.SelectedRow!.Update();
                model.Current.SshVerified = true;
                model.TabCommand.Execute(tab);
                window.UpdateLayout();
                bool ready = tab switch
                {
                    "0" => model.InfoVisible,
                    "3" => model.NetworkVisible && model.Network?.Snapshot.SshAddress == model.Current.Host,
                    "6" => model.FilesVisible && model.Files?.Entries.Length > 0 && model.Files.DiskRows.Length > 0,
                    "5" => model.TerminalVisible && model.Terminal?.Connected == true,
                    "2" => model.ReportVisible && model.StatusReport.Contains(model.Current.Unit),
                    _ => model.VersionsVisible && model.CanRestoreRelease && model.VersionText.Contains("1.4.2") && model.VersionText.Contains("1.4.1")
                };
                if (!ready || model.ConnectionPrompt.Length != 0)
                    throw new InvalidOperationException("Verified details unavailable " + tab);
                model.Current.SshVerified = false;
            }
            model.Current.SshVerified = true;
            model.TabCommand.Execute("1");
            window.UpdateLayout();
            if (!monitorPanel.IsVisible || model.VersionText.Length != 0 || model.Metrics.Count != 4 || model.ConnectionPrompt.Length != 0 || model.CanTestConnection)
                throw new InvalidOperationException("Connected monitor did not restore metrics");
            model.Current.SshVerified = false;
            model.SelectedRow = model.Rows[0];
            if (model.PackageRows.Count(row => row.Selected) != 2)
                throw new InvalidOperationException("Multiple packages");
            await CheckMetricLayoutAsync(window, model, compact);
            var search = workspace.ServerPane.Search;
            await CheckSearchAsync(search, model, "192.168.10.11", 1);
            CheckOverrideSelection(window, model);
            if (workspace.ProjectTotals.DataContext is not DeploymentSummary(8, 1, 1))
                throw new InvalidOperationException("Search changed project totals");
            await CheckRolloutAsync(window, model, true);
            model.Query = "no matching host";
            CheckVisitButtons(window, model);
            if (model.PackageRows.Any(row => model.VisitPackageCommand.CanExecute(row)))
                throw new InvalidOperationException("Visit action retained a hidden host");
            if (model.Current != null || model.SelectedRow != null || model.CanMonitor || model.ActiveChoice != null || model.SelectedPackageRow != null)
                throw new InvalidOperationException("Invisible selection remained actionable");
            model.Query = "192.168.10.12";
            CheckVisitButtons(window, model);
            Capture(window, "package-visit.png");
            if (model.VisitPackageCommand.CanExecute(model.PackageRows[0]) || !model.VisitPackageCommand.CanExecute(model.PackageRows[1]) ||
                model.PackageRows[1].VisitAddress?.AbsoluteUri != "http://192.168.10.12:7010/")
                throw new InvalidOperationException("Visit action did not follow server selection");
            if (model.SelectedRow == null || model.Current?.Host != "192.168.10.12" || model.SelectedPackageRow != model.PackageRows[1])
                throw new InvalidOperationException("Selection did not follow search");
            await CheckSearchAsync(search, model, "", 8);
            var staleRow = model.Rows[0];
            model.Project = model.Projects.Single(scope => scope.Key == "Gateway");
            await Task.Delay(100);
            var filteredRow = model.SelectedRow;
            staleRow.MenuCommand.Execute(null);
            if (staleRow.MenuOpen || !ReferenceEquals(model.SelectedRow, filteredRow))
                throw new InvalidOperationException("An obsolete row changed selection after filtering");
            if (model.Rows.Count != 4 || model.Current?.Project != "Gateway" ||
                workspace.ProjectTotals.DataContext is not DeploymentSummary(4, 0, 0))
                throw new InvalidOperationException("Project selection");
            model.Project = model.Projects[0];
            await Task.Delay(100);
            var servers = Descendants(window).OfType<Ui.ListView>().First(x => x.Name == "Servers");
            servers.SelectedIndex = 1;
            await Task.Delay(80);
            if (model.Current != model.Rows[1].Server || model.PackageRows.Count(row => row.Selected) != 1)
                throw new InvalidOperationException("Selection");
            await CheckRowActionAsync(servers, model, model.Rows[0], model.Rows[0].DeployCommand);
            model.TabCommand.Execute("2");
            model.Rows[1].Server.Report = "before-test";
            await CheckRowActionAsync(servers, model, model.Rows[1], model.Rows[1].TestCommand);
            if (model.Current?.Report != "before-test")
                throw new InvalidOperationException("Preflight competed with the test connection command");
            await CheckRowActionAsync(servers, model, model.Rows[0], model.Rows[0].CancelCommand);
            model.TabCommand.Execute("1");
            servers.SelectedIndex = 1;
            await CheckRowActionAsync(servers, model, model.Rows[0], model.Rows[0].MenuCommand);
            var popup = Descendants(servers).OfType<Ui.Flyout>().Single(item => item.DataContext == model.Rows[0]);
            var host = await MenuPreviewChecks.FlyoutAsync(popup);
            if (!popup.IsOpen || popup.Content is not FrameworkElement { IsVisible: true } ||
                !Descendants((FrameworkElement)popup.Content).OfType<TextBlockEx>().Any(label => label.Text.Contains(model.Current!.Unit)))
                throw new InvalidOperationException("Menu");
            CheckSelectionColors((FrameworkElement)popup.Content);
            var shell = (FrameworkElement)host.Child;
            var menu = (FrameworkElement)popup.Content;
            var inset = menu.TranslatePoint(new Point(), shell);
            if (inset.X > 2 || inset.Y > 2 || shell.ActualWidth - menu.ActualWidth - inset.X > 2 ||
                shell.ActualHeight - menu.ActualHeight - inset.Y > 2 ||
                popup.Background != workspace.FindResource("WindowBackgroundBrush"))
                throw new InvalidOperationException($"Unexpected server menu frame {inset}, {shell.RenderSize} / {menu.RenderSize}");
            Capture(shell, "service-menu.png");
            if (!Descendants((FrameworkElement)popup.Content).OfType<Ui.ListView>().Any(list => list.Items.Count > 10))
                throw new InvalidOperationException("Menu commands");
            model.Current!.Report = "pending";
            await model.Rows[0].Actions.Single(action => action.Glyph == "clipboard-check").Command.ExecuteAsync(null);
            if (!model.ReportVisible || !model.StatusReport.Contains("Monitor") || model.Rows[0].MenuOpen)
                throw new InvalidOperationException("Preflight menu did not start checks");
            model.Current.Report = "preserve-report";
            model.Relocalize();
            if (model.Current.Report != "preserve-report")
                throw new InvalidOperationException("Language refresh started another preflight");
            foreach (int tab in new[] { 1, 2, 4 })
            {
                model.TabCommand.Execute(tab.ToString());
                await Task.Delay(200);
                CheckSelectionColors(window);
                if (Descendants(window).OfType<Ui.Button>().Any(item => item.IsVisible && item.Command == model.RefreshSnapshotCommand))
                    throw new InvalidOperationException("Server refresh outside information tab");
                if (tab == 1)
                    Capture(window, "resources.png");
                if (tab == 2)
                {
                    if (!model.StatusReport.Contains("Monitor") || !model.StatusReport.Contains("Gateway") ||
                        model.PreflightItems.Count != 2 || model.PreflightItems.Any(item => !item.IsPreview || item.Passed))
                        throw new InvalidOperationException("Preflight did not run for both assigned packages");
                    Capture(window, "preflight.png");
                    CheckResultLabels(workspace.ResultPane.Checks);
                    model.SelectedRow = model.Rows[1];
                    if (model.StatusReport.Contains("Monitor") || !model.StatusReport.Contains(model.Current!.Unit) || model.PreflightItems.Count != 1)
                        throw new InvalidOperationException("Preflight did not follow server selection");
                    model.SelectedRow = model.Rows[0];
                }
            }
            model.TabCommand.Execute("0");
            await Task.Delay(180);
            var originalSnapshot = model.Current!.Snapshot ?? throw new InvalidOperationException("Missing demo snapshot");
            if (!model.InfoVisible || !model.SnapshotSystem.Contains(originalSnapshot.Host) || !model.SnapshotGpu.Contains("4090"))
                throw new InvalidOperationException("Server snapshot fields");
            var systemRows = Descendants(window).OfType<Workbench>().Single().SystemRows;
            if (!systemRows.IsVisible || systemRows.Parent is not System.Windows.Controls.StackPanel ||
                systemRows.ColumnDefinitions[0].ActualWidth != 145 || systemRows.RowDefinitions.Count != 6)
                throw new InvalidOperationException("System readings must align with the server detail rows");
            var details = Descendants(window).OfType<Workbench>().Single().ServerDetails;
            var actions = Descendants((FrameworkElement)details.Header).OfType<Ui.Button>().Where(item => item.IsVisible).ToArray();
            var refresh = actions.Single(item => item.Command == model.RefreshSnapshotCommand);
            var edit = actions.Single(item => item.Command == model.EditCommand);
            if (refresh.TranslatePoint(new Point(refresh.ActualWidth, 0), edit).X > 0 ||
                Descendants(details).OfType<TextBlockEx>().Count(item => item.IsVisible && item.Text == model.CurrentName) != 1)
                throw new InvalidOperationException("Expected one server title with refresh left of edit");
            Capture(window, "snapshot.png");
            await ((IAsyncRelayCommand)refresh.Command).ExecuteAsync(null);
            if (model.Current.Snapshot?.Reading.At <= originalSnapshot.Reading.At || !model.InfoVisible)
                throw new InvalidOperationException("Manual snapshot refresh");
            model.SelectedRow = model.Rows[1];
            if (model.SnapshotSystem.Contains(originalSnapshot.Host))
                throw new InvalidOperationException("Snapshot leaked between hosts");
            model.SelectedRow = model.Rows[0];
            await model.RemovePackageCommand.ExecuteAsync(model.PackageRows[1]);
            var packageList = Descendants(window).OfType<Ui.ListView>().Single(item => item.ItemsSource == model.PackageRows);
            if (packageList.SelectedItem != model.PackageRows[1] || model.ActiveChoice != model.PackageRows[0])
                throw new InvalidOperationException("The delete command lost its row or changed the active service");
            var editPackage = await OpenPackageMenuAsync(packageList, model, model.PackageRows[0], model.EditPackageCommand);
            var capture = window.Dispatcher.InvokeAsync(async () =>
            {
                await Task.Delay(650);
                var dialog = window.OwnedWindows.OfType<WorkspaceDialog>().Single();
                try
                {
                    var editor = (PackageEditorViewModel)dialog.DataContext;
                    if (model.PackageRows[0].MenuOpen || packageList.SelectedItem != model.PackageRows[0])
                        throw new InvalidOperationException("The editor opened before its row was selected");
                    var panel = Descendants(dialog).OfType<PackageEditor>().Single().ConnectionPanel;
                    if (editor.Section != 0 || !panel.IsVisible || editor.Connection.Source != editor.Publish.Source)
                        throw new InvalidOperationException("Unified publish settings");
                    CheckPackageEdges(dialog);
                    Capture(dialog, "connection.png");
                    editor.SectionCommand.Execute("1");
                    await Task.Delay(150);
                    CheckPackageEdges(dialog);
                    Capture(dialog, "editor.png");
                    if (!editor.UnitText.Contains("[Service]"))
                        throw new InvalidOperationException("Live preview");
                    editor.Publish.RestartOnFailure = false;
                    editor.UnitCommand.Execute(null);
                    if (!editor.UnitText.Contains("Restart=no"))
                        throw new InvalidOperationException("Disabled restart");
                    editor.UnitCommand.Execute(null);
                    editor.Publish.AlwaysRestart = true;
                    if (!editor.Publish.RestartOnFailure)
                        throw new InvalidOperationException("Always restart includes failure");
                    editor.Publish.RestartOnFailure = false;
                    if (editor.Publish.AlwaysRestart)
                        throw new InvalidOperationException("Disabled restart includes success");
                    editor.Publish.RestartOnFailure = true;
                    editor.SectionCommand.Execute("0");
                    await Task.Delay(120);
                    editor.ManualSource = true;
                    await Task.Delay(80);
                    var controls = Descendants(dialog).OfType<TextBoxEx>().ToArray();
                    var entry = controls.Single(field => field.Text == "Monitor.dll");
                    entry.Text = "Changed.dll";
                    var originalHeight = dialog.Height;
                    dialog.Height += 32;
                    await Task.Delay(150);
                    CheckPackageEdges(dialog);
                    dialog.Height = originalHeight - 20;
                    await Task.Delay(150);
                    CheckPackageEdges(dialog);
                    dialog.Height = originalHeight;
                    var health = controls.Single(field => field.Name == "HealthField");
                    health.Focus();
                    health.SelectAll();
                    health.SelectedText = "http://127.0.0.1:7000/health";
                    await Task.Delay(150);
                    CheckPackageEdges(dialog);
                    if (editor.Section != 0 || editor.Publish.HealthUrl != health.Text || !health.IsKeyboardFocusWithin)
                        throw new InvalidOperationException("Health URL must be editable in publish settings");
                    Capture(dialog, "health.png");
                    await Task.Delay(100);
                    editor.SectionCommand.Execute("1");
                    await Task.Delay(100);
                    if (health.IsVisible || editor.Publish.HealthUrl != "http://127.0.0.1:7000/health")
                        throw new InvalidOperationException("Switching sections lost the health URL");
                    var url = controls.Single(field => field.Name == "EnvironmentEditor");
                    url.Clear();
                    editor.AddEnvironmentCommand.Execute(null);
                    await Task.Delay(100);
                    url.Focus();
                    url.Select(url.Text.IndexOf("127.0.0.1:7000", StringComparison.Ordinal), "127.0.0.1:7000".Length);
                    url.SelectedText = "0.0.0.0:7011";
                    url.Select(url.Text.IndexOf("localhost,127.0.0.1", StringComparison.Ordinal) + "localhost,127.0.0.1".Length, 0);
                    url.SelectedText = ",0.0.0.0";
                    await Task.Delay(100);
                    if (!editor.CommandPreview.Contains("http://0.0.0.0:7011") || !editor.Publish.EnvironmentText.Contains("127.0.0.1,0.0.0.0"))
                        throw new InvalidOperationException("Environment textbox editing");
                    Capture(dialog, "environment.png");
                    if (editor.Connection.StartIp != "0.0.0.0" || editor.Connection.StartPort != "7011")
                        throw new InvalidOperationException("Address sync");
                    if (!editor.CommandPreview.Contains("/Changed.dll"))
                        throw new InvalidOperationException("Command preview");
                    editor.UnitCommand.Execute(null);
                    await Task.Delay(200);
                    var unit = controls.Single(field => field.Name == "UnitEditor");
                    if (!unit.IsVisible || !unit.Text.Contains("[Install]") || !unit.Text.Contains("Changed.dll"))
                        throw new InvalidOperationException("Unit text preview");
                    unit.SelectAll();
                    unit.SelectedText = unit.Text.Replace(":7011", ":7033").Replace("RestartSec=5", "RestartSec=8");
                    await Task.Delay(150);
                    CheckPackageEdges(dialog);
                    Capture(dialog, "unit.png");
                    editor.UnitCommand.Execute(null);
                    await Task.Delay(150);
                    if (editor.EditingUnit || !editor.CommandPreview.Contains(":7033") || !url.Text.Contains(":7033"))
                        throw new InvalidOperationException("Unit edit: " + editor.Error);
                }
                finally { dialog.Close(); }
            });
            var editPeer = new System.Windows.Automation.Peers.ButtonAutomationPeer(editPackage);
            ((System.Windows.Automation.Provider.IInvokeProvider)editPeer).Invoke();
            await capture.Task.Unwrap();
            if (model.Current?.Entry != "Monitor.dll" || packageList.SelectedItem != model.PackageRows[0])
                throw new InvalidOperationException("Edit isolation");
            var serverDialog = CaptureDialogAsync(window, "server.png");
            model.EditCommand.Execute(null);
            await serverDialog;
            var dialogs = InjectionWpf.GetService<IDesktopDialogs>();
            await CheckMessageBoxAsync(window, dialogs, false);
            await CheckMessageBoxAsync(window, dialogs, true);
            using var import = new ImportViewModel([new Target { Name = "Demo" }], []);
            var review = CaptureDialogAsync(window, "import.png");
            dialogs.Review(import);
            await review;
            Target? saved = null;
            var fresh = new PackageEditorViewModel(null, _ => Task.CompletedTask);
            if (!fresh.Publish.EnvironmentText.Contains("NO_PROXY=localhost") || !fresh.Publish.EnvironmentText.Contains("ASPNETCORE_URLS=http://127.0.0.1:7000"))
                throw new InvalidOperationException("New environment defaults");
            fresh.Connection.StartIp = "0.0.0.0";
            fresh.Connection.StartPort = "7123";
            if (!fresh.Publish.EnvironmentText.Contains("ASPNETCORE_URLS=http://0.0.0.0:7123"))
                throw new InvalidOperationException("Address controls");
            Target? linked = null;
            var binding = new ServerEditorViewModel(null, false, [model.PackageRows[0].Package], server => { linked = server; return Task.CompletedTask; }, () => model.PackageRows[1].Package);
            binding.Connection.Name = "Test";
            binding.Connection.Project = "Preview";
            binding.Connection.Host = "localhost";
            binding.AddPackageCommand.Execute(null);
            await binding.SaveCommand.ExecuteAsync(null);
            if (linked?.PackageIds.Length != 2 || linked.Host != "localhost")
                throw new InvalidOperationException("Package selection: " + binding.Error);
            model.ActivatePackageCommand.Execute(model.PackageRows[1]);
            if (model.Current?.Service != "snet-gateway" || model.PackageRows.Count(row => row.Selected) != 2 ||
                !ReferenceEquals(model.Current, model.SelectedRow?.Server) || !model.PackageRows[1].IsActive ||
                model.Current.PackageIds[0] != model.PackageRows[0].Package.Id)
                throw new InvalidOperationException("Switch package");
            model.ActivatePackageCommand.Execute(model.PackageRows[0]);
            var snapshot = new PackageEditorViewModel(model.PackageRows[0].Package, value => { saved = value.Settings; return Task.CompletedTask; });
            snapshot.Publish.UserService = true;

            snapshot.Publish.EnvironmentText = "ASPNETCORE_URLS=http://localhost:99999";
            await snapshot.SaveCommand.ExecuteAsync(null);
            if (saved != null || snapshot.Error == "")
                throw new InvalidOperationException("Validation");
            snapshot.Publish.EnvironmentText = "NO_PROXY=localhost,127.0.0.1,0.0.0.0\nASPNETCORE_URLS=http://0.0.0.0:7022";
            snapshot.Publish.HealthUrl = "http://127.0.0.1:7022/health";
            await snapshot.SaveCommand.ExecuteAsync(null);
            if (saved is not { UserService: true, ListenUrl: "http://0.0.0.0:7022" } ||
                Config.Export([saved]).Contains("preview-only") || model.Current.UserService)
                throw new InvalidOperationException("Settings round trip");
            var reopened = new PackageEditorViewModel(PackageProfile.From(saved, "Demo"), _ => Task.CompletedTask);
            if (reopened.Publish.HealthUrl != "http://127.0.0.1:7022/health" ||
                !reopened.Publish.EnvironmentText.Contains("NO_PROXY=localhost,127.0.0.1,0.0.0.0") ||
                !reopened.Publish.EnvironmentText.Contains("ASPNETCORE_URLS=http://0.0.0.0:7022"))
                throw new InvalidOperationException("Reopen environment");
            await EditorChecks.RunAsync(window, model);
            await CheckLanguageAsync(window, model, workspace);
            await window.SkinCommand.ExecuteAsync(null);
            await Task.Delay(200);
            VerifyTheme(window);
            CheckSelectionColors(window);
            await window.SkinCommand.ExecuteAsync(null);
            await Task.Delay(200);
            VerifyTheme(window);
            await CheckConnectionLossAsync(window, model);
            window.Close();
        }
        catch (Exception error)
        {
            File.WriteAllText("smoke-error.txt", error.ToString());
            Application.Current.Shutdown(1);
        }
    }
}
