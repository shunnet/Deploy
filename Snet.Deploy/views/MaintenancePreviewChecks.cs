using System.Windows.Threading;
using System.Windows.Media;
using MaterialDesignThemes.Wpf;
using Snet.Windows.Controls.property;
using Snet.Windows.Controls.property.wpf;

namespace Snet.Deploy;

/// <summary>通过入口启动真实 WPF 批量运维窗口，只使用内存演示数据。</summary>
internal static class MaintenancePreviewChecks
{
    /// <summary>核对弹窗模态、默认勾选、结果和关闭后的选择。</summary>
    /// <param name="window">主窗口。</param>
    /// <param name="model">演示工作台。</param>
    /// <param name="workspace">已载入的工具栏。</param>
    /// <returns>交互完成任务。</returns>
    internal static async Task RunAsync(MainWindow window, MainWindowModel model, Workbench workspace)
    {
        var before = model.Current;
        int tab = model.Tab;
        if (workspace.MaintenanceButton.Command != model.MaintenanceCommand || !workspace.MaintenanceButton.IsVisible)
            throw new InvalidOperationException("Maintenance toolbar");
        var inspect = InspectAsync(window);
        await model.MaintenanceCommand.ExecuteAsync(null);
        await inspect;
        if (before == null) throw new InvalidOperationException("Missing preview server");
        var selected = model.SelectedRow;
        try
        {
            foreach (var row in model.Rows.Take(2))
            {
                model.SelectedRow = row;
                var host = row.Server;
                var package = host.ActivePackageId;
                Func<Task>? diagnose = null;
                model.AddOperations(host, (_, label, execute) =>
                {
                    if (label == App.Translate("DiagnoseCurrentService")) diagnose = execute;
                });
                if (diagnose == null) throw new InvalidOperationException("Missing server diagnostics action");
                var checking = CheckDiagnosisAsync(window, host, package);
                await diagnose();
                await checking;
                if (!ReferenceEquals(host, model.Current) || host.ActivePackageId != package)
                    throw new InvalidOperationException("Diagnostics changed the target");
            }
        }
        finally { model.SelectedRow = selected; }
        if (!ReferenceEquals(before, model.Current) || model.Tab != tab)
            throw new InvalidOperationException("Maintenance changed the main selection");
    }

    /// <summary>服务器更多菜单只自动执行当前包的一个只读检查，不能沿用批量勾选。</summary>
    /// <param name="owner">离线工作台。</param>
    /// <param name="host">触发诊断时的目标。</param>
    /// <param name="package">触发时的服务包编号。</param>
    /// <returns>核验范围和详情后关闭诊断窗口的任务。</returns>
    static async Task CheckDiagnosisAsync(MainWindow owner, Target host, Guid package)
    {
        await Dispatcher.Yield(DispatcherPriority.ContextIdle);
        var dialog = owner.OwnedWindows.OfType<MaintenanceWindow>().Single();
        try
        {
            var model = dialog.Model;
            for (int attempt = 0; attempt < 100 && (model.Busy || model.Selected == null); attempt++)
                await Task.Delay(30);
            if (model.Results.Count != 1 || model.Selected?.Result.Step is not { Task: MaintenanceTask.Diagnostics } step ||
                !ReferenceEquals(step.Host, host) || step.Target.ActivePackageId != package || step.RequiresConfirmation)
                throw new InvalidOperationException("Unexpected diagnostic target or operation: " + model.Notice);
            dialog.UpdateLayout();
            bool busy = host.State == TargetState.Deploying;
            if (model.Selected.Result.Status != (busy ? "skipped" : "success"))
                throw new InvalidOperationException("Unexpected diagnostic status: " + model.Selected.Result.Output);
            PreviewChecks.Capture(dialog, busy ? "service-diagnostics-busy.png" : "service-diagnostics.png");
        }
        finally { dialog.Close(); }
    }

    /// <summary>确认演示模式执行多台时不连接设备，断线和忙碌行保留跳过说明。</summary>
    /// <param name="owner">模态弹窗的所有者。</param>
    /// <returns>截取常规和紧凑窗口的任务。</returns>
    static async Task InspectAsync(MainWindow owner)
    {
        await Dispatcher.Yield(DispatcherPriority.ContextIdle);
        var dialog = owner.OwnedWindows.OfType<MaintenanceWindow>().Single();
        try
        {
            var model = dialog.Model;
            if (model.Targets.Checked.Length != 0)
                throw new InvalidOperationException("Maintenance must not select any server by default");
            model.SelectVisibleCommand.Execute(null);
            await model.RunCommand.ExecuteAsync(null);
            await Task.Delay(140);
            if (model.Busy || model.Results.Count != 8 || !model.CanExport || model.CanRetry)
                throw new InvalidOperationException("Maintenance result count " + model.Results.Count + " " + model.Notice);
            dialog.UpdateLayout();
            CheckLimits(dialog);
            CheckTargetIndent(dialog);
            PreviewChecks.Capture(dialog, "maintenance.png");
            await CheckLogAsync(dialog);
            model.Tasks.Single(item => item.Task == MaintenanceTask.Restart).Command.Execute(null);
            model.Package = model.Packages[1];
            var inspect = CancelReviewAsync(dialog);
            await model.RunCommand.ExecuteAsync(null);
            await inspect;
            if (model.Results.Count != 8 || model.Results.Any(row => row.Result.Step.Task != MaintenanceTask.SystemInfo))
                throw new InvalidOperationException("Canceled changes replaced read-only results");
            dialog.Width = dialog.MinWidth;
            dialog.Height = dialog.MinHeight;
            await Task.Delay(120);
            CheckLimits(dialog);
            CheckTargetIndent(dialog);
            CheckResultRow(dialog);
            CheckLogColors(dialog);
            PreviewChecks.Capture(dialog, "maintenance-small.png");
            CheckFilteredBranch();
        }
        finally { dialog.Close(); }
    }

    /// <summary>在真实 Snet 编辑器中核对摘要高亮、单项详情、返回日志和历史切换。</summary>
    /// <param name="dialog">已完成离线预览任务的弹窗。</param>
    /// <returns>所有切换完成且恢复日志视图的任务。</returns>
    static async Task CheckLogAsync(MaintenanceWindow dialog)
    {
        var model = dialog.Model;
        var editor = dialog.ResultLog;
        string overview = editor.Text;
        if (model.HasSelection || !editor.IsReadOnly || !editor.WordWrap || overview != model.Detail ||
            !model.Results.All(row => overview.Contains(row.Summary, StringComparison.Ordinal)))
            throw new InvalidOperationException("Batch log did not display all completion times");
        CheckResultRow(dialog);
        CheckLogColors(dialog);
        var row = model.Results.First(item => item.Result.Status == "skipped");
        dialog.ResultList.SelectedItem = row;
        await Dispatcher.Yield(DispatcherPriority.ContextIdle);
        if (!dialog.ShowLog.IsEnabled || editor.Text != row.Detail || !editor.Text.StartsWith("[ Warn ] " + row.Time, StringComparison.Ordinal))
            throw new InvalidOperationException("Selected result did not show the original timestamp and warning");
        PreviewChecks.Capture(dialog, "maintenance-detail.png");
        await model.HistoryCommand.ExecuteAsync(null);
        await Dispatcher.Yield(DispatcherPriority.ContextIdle);
        if (editor.IsVisible || dialog.ShowLog.IsVisible || !dialog.HistoryLog.IsVisible ||
            dialog.HistoryLog.Text != model.HistoryText || !model.HistoryText.StartsWith("[ Warn ] ", StringComparison.Ordinal))
            throw new InvalidOperationException("Maintenance history did not isolate the skipped batch summary");
        PreviewChecks.Capture(dialog, "maintenance-history.png");
        await model.HistoryCommand.ExecuteAsync(null);
        if (!dialog.ShowLog.IsVisible || editor.Text != row.Detail)
            throw new InvalidOperationException("History replaced the selected result");
        dialog.ShowLog.Command.Execute(null);
        await Dispatcher.Yield(DispatcherPriority.ContextIdle);
        if (dialog.ResultList.SelectedItem != null || dialog.ShowLog.IsEnabled || editor.Text != overview)
            throw new InvalidOperationException("Batch log did not restore after detail view");
    }

    /// <summary>从真实编辑器分别取出跳过和成功的结果行，避免小屏滚动后仅检查到末尾的成功日志。</summary>
    /// <param name="dialog">已显示本批次完整摘要的运维窗口。</param>
    static void CheckLogColors(MaintenanceWindow dialog)
    {
        var editor = dialog.ResultLog;
        var view = editor.TextArea.TextView;
        var overview = editor.Text;
        var colors = new HashSet<Color>();
        foreach (string status in new[] { "skipped", "success" })
        {
            string summary = dialog.Model.Results.First(item => item.Result.Status == status).Summary;
            int offset = overview.IndexOf(summary, StringComparison.Ordinal);
            if (offset < 0)
                throw new InvalidOperationException($"Missing {status} summary in the batch log");
            var line = view.GetOrConstructVisualLine(editor.Document.GetLineByOffset(offset));
            var inks = line.Elements.Select(element => element.TextRunProperties.ForegroundBrush)
                .OfType<SolidColorBrush>().Select(brush => brush.Color).ToHashSet();
            if (inks.Count < 2)
                throw new InvalidOperationException($"Missing {status} highlighting in the batch log");
            colors.UnionWith(inks);
        }
        if (colors.Count < 3)
            throw new InvalidOperationException($"Expected normal text, warnings and successful results in the batch log, got {colors.Count} colors");
    }

    /// <summary>窗口收窄时检查结果列表的行尾始终留在可见范围内。</summary>
    /// <param name="dialog">已完成布局的运维窗口。</param>
    static void CheckResultRow(MaintenanceWindow dialog)
    {
        dialog.UpdateLayout();
        var list = dialog.ResultList;
        if (list.ItemContainerGenerator.ContainerFromIndex(0) is not FrameworkElement row ||
            row.ActualWidth <= 0 || row.ActualWidth > list.ActualWidth + 1)
            throw new InvalidOperationException("Maintenance result clipped by the list viewport");
    }

    /// <summary>测量项目、未分组与设备的实际勾选框和标题，防止隐藏箭头后设备行左移。</summary>
    /// <param name="dialog">已完成布局的批量运维窗口。</param>
    static void CheckTargetIndent(MaintenanceWindow dialog)
    {
        var list = dialog.Hosts;
        double check = 0, title = 0;
        for (int index = 0; index < 3; index++)
        {
            if (list.ItemContainerGenerator.ContainerFromIndex(index) is not FrameworkElement row ||
                row.DataContext is not MaintenanceNode node || node.IsGroup != (index < 2))
                throw new InvalidOperationException("Missing maintenance project, group or server row");
            var parts = PreviewChecks.Descendants(row).OfType<FrameworkElement>().ToArray();
            var icon = parts.OfType<PackIcon>().Single(item => item.Name == "NodeIcon" && item.IsVisible);
            if (icon.Kind != node.Icon || icon.ActualWidth < 14 || icon.ActualHeight < 14)
                throw new InvalidOperationException("Maintenance tree icon missing");
            double left = parts.Single(item => item.Name == "NodeCheck" && item.IsVisible).TranslatePoint(new Point(), list).X;
            double text = parts.Single(item => item.Name == "NodeTitle" && item.IsVisible).TranslatePoint(new Point(), list).X;
            if (index > 0 && (Math.Abs(left - check - 12) > 1 || Math.Abs(text - title - 12) > 1))
                throw new InvalidOperationException($"Maintenance row {index} indent mismatch: {left - check}, {text - title}");
            check = left;
            title = text;
        }
    }

    /// <summary>筛选后保留项目、八级目录和设备的完整层次，不把末级设备拍平到上级。</summary>
    static void CheckFilteredBranch()
    {
        var targets = new MaintenanceTargets([
            new Target { Project = "Plant", GroupPath = "A/B/C/D/E/F/G/H", Name = "Device" },
            new Target { Project = "Plant", Name = "Other" }
        ]) { Search = "Device" };
        if (targets.Nodes.Length != 10 || targets.Nodes[^1].IsGroup ||
            targets.Nodes.Where((node, index) => node.Indent.Left != index * 12).Any())
            throw new InvalidOperationException("Filtered maintenance tree lost a group level");
    }

    /// <summary>防止普通或最小窗口内的并发、间隔和超时输入框折叠或丢失绑定。</summary>
    /// <param name="dialog">已布局的运维窗口。</param>
    static void CheckLimits(MaintenanceWindow dialog)
    {
        var inputs = PreviewChecks.Descendants(dialog).OfType<TextBoxEx>()
            .Where(box => box.Name == "LimitValue" && box.IsVisible && box.ActualWidth >= 40 && box.ActualHeight > 0)
            .Select(box => box.Text);
        if (!inputs.SequenceEqual(["1", "10", "60"]))
            throw new InvalidOperationException("Maintenance parameter editors unavailable");
    }

    /// <summary>审核窗口必须包含所有设备和有效命令，直接关闭不能执行重启。</summary>
    /// <param name="owner">运维窗口。</param>
    /// <returns>检查并取消审核的任务。</returns>
    static async Task CancelReviewAsync(MaintenanceWindow owner)
    {
        await Dispatcher.Yield(DispatcherPriority.ContextIdle);
        var review = owner.OwnedWindows.OfType<MaintenanceConfirmation>().Single();
        try
        {
            review.UpdateLayout();
            if (review.PreviewList.Items.Count != 8 || !review.Confirm.IsVisible ||
                !review.PreviewList.Items.Cast<object>().Any(item => item.ToString()!.Contains("restart snet-monitor.service")))
                throw new InvalidOperationException("Incomplete batch confirmation");
            PreviewChecks.Capture(review, "maintenance-confirm.png");
        }
        finally { review.Close(); }
    }
}
