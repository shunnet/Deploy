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
            node.ToggleCommand.Execute(null);
            await Dispatcher.Yield(DispatcherPriority.ContextIdle);
            if (model.ServerEntries.Contains(node.Members.First()) || model.SelectActionRow(node.Members[1]) || !ReferenceEquals(model.Current, current))
                throw new InvalidOperationException("Collapsed group changed active SSH session");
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
}
