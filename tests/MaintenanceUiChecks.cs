using Snet.Deploy;

namespace Snet.Deploy;

/// <summary>仅用离线任务检查批量运维的树形选择、审核、重试、汇总与本机设置。</summary>
internal static class MaintenanceUiChecks
{
    /// <summary>验证模型不会扩大执行范围，或因隐藏、重试而绕开原有确认。</summary>
    /// <param name="root">本次本机回归的隔离目录。</param>
    /// <param name="check">成功路径断言。</param>
    /// <param name="reject">无效数据断言。</param>
    /// <returns>离线运维回归任务。</returns>
    internal static async Task RunAsync(string root, Action<bool, string> check, Action<Action, string> reject)
    {
        var package = PackageProfile.From(new Target { Source = "demo.zip", Entry = "demo.dll" }, "Monitor");
        var first = new Target
        {
            Name = "fixture-a", Project = "Factory", GroupPath = "line1/test", Tags = ["front"], Host = "192.0.2.1",
            PackageIds = [package.Id], SshVerified = true, Secret = "private-marker"
        };
        var second = first with { SessionId = Guid.NewGuid(), Name = "fixture-b", Host = "192.0.2.2", Tags = ["back"] };
        var targets = new MaintenanceTargets([first, second, first]);
        var separate = new MaintenanceTargets([first, second with { GroupPath = "Line1/test" },
            second with { SessionId = Guid.NewGuid(), Project = "factory", Name = "other" }]);
        separate.Nodes.Single(node => node.Title == "Line1").ToggleCommand.Execute(null);
        check(separate.Checked.Length == 1 && separate.Checked[0].SessionId == second.SessionId,
            "Project and group names remain case-sensitive for bulk selection");
        check(targets.Checked.Length == 0 && targets.Nodes.Length == 5, "Maintenance starts empty and groups nested servers by project without duplicates");
        targets.Nodes[1].ToggleCommand.Execute(null);
        targets.Nodes[0].ExpandCommand!.Execute(null);
        check(targets.Checked.Length == 2 && targets.Nodes.Length == 1, "Group selection survives tree collapse");
        targets.Nodes[0].ExpandCommand!.Execute(null);
        targets.Search = "#back";
        check(targets.Nodes.Length == 4 && targets.HiddenCount == 1, "Tag search reports hidden selected servers");
        targets.ClearCommand.Execute(null);
        targets.SelectVisibleCommand.Execute(null);
        check(targets.Checked.SequenceEqual([second]), "Select matching servers only and clear all including hidden");
        int calls = 0;
        var quick = new QuickCommand { Name = "Check", Group = "Local", Command = "echo {{ServerName}}", AllowBatch = true };
        var engine = new MaintenanceEngine([first, second], [package], [quick], true)
        {
            Simulation = (step, _) =>
            {
                calls++;
                if (calls == 1)
                    throw new InvalidOperationException("fixture");
                return Task.FromResult("example");
            }
        };
        var model = new MaintenanceWindowModel(engine);
        await model.LoadAsync();
        model.Limits[0].LessCommand.Execute(null);
        model.Limits[1].MoreCommand.Execute(null);
        check(model.Capture().Concurrency == 1 && model.Capture().IntervalSeconds == 11, "Maintenance steppers retain the minimum concurrency and adjust delay");
        model.Limits[2].Text = "601";
        reject(() => model.Capture(), "Invalid timeout draft cannot silently reuse a previous setting");
        model.Limits[2].Text = "60";
        model.Targets.SelectVisibleCommand.Execute(null);
        model.Targets.Search = first.Host;
        await model.RunCommand.ExecuteAsync(null);
        check(calls == 0 && model.Results.Count == 0, "Hidden devices require explicit scope review even for checks");
        model.Targets.Search = "";
        model.StopOnFailure = false;
        await model.RunCommand.ExecuteAsync(null);
        check(calls == 2 && model.CanRetry && model.Results.Count == 2 && model.Editable, "A failed offline fixture preserves the successful device result");
        CheckLog(model, check);
        bool reviewed = false;
        model.ConfirmExecution = (steps, _) =>
        {
            reviewed = !model.Editable && steps.Count == 1 && steps[0].Host == first;
            return true;
        };
        model.Targets.ClearCommand.Execute(null);
        await model.RetryCommand.ExecuteAsync(null);
        check(reviewed && calls == 3 && !model.CanRetry && model.Results.Count == 1, "Retry reviews only the failed device and ignores newly checked targets");
        check(!model.HasSelection && !model.Detail.Contains("[ Error ]", StringComparison.Ordinal) &&
            !model.Detail.Contains(second.Name, StringComparison.Ordinal) && model.Detail.Contains(model.Results[0].Summary, StringComparison.Ordinal),
            "Retry starts a fresh log for the reviewed targets");
        model.Targets.SelectVisibleCommand.Execute(null);
        void Toggle(MaintenanceTask task) => model.Tasks.Single(item => item.Task == task).Command.Execute(null);
        Toggle(MaintenanceTask.Restart);
        reject(() => model.Capture(), "Service changes require explicitly choosing a package");
        model.Package = model.Packages[1];
        model.ConfirmExecution = (steps, options) =>
        {
            reviewed = steps.Count == 2 && steps.All(step => step.RequiresConfirmation &&
                step.Target.Unit == package.Settings.Unit && step.Command.Length > 0) && options.Concurrency == 1;
            return false;
        };
        reviewed = false;
        await model.RunCommand.ExecuteAsync(null);
        check(reviewed && calls == 3 && model.Results.Count == 1, "Cancel service review preserves results and dispatches no changes");
        Toggle(MaintenanceTask.QuickCommand);
        reject(() => model.Capture(), "Batch shortcut must be selected explicitly");
        model.Command = model.Commands[1];
        reviewed = false;
        model.ConfirmExecution = (steps, _) =>
        {
            reviewed = steps.Count == 2 && steps.All(step => step.Command.Contains(step.Host.Name, StringComparison.Ordinal));
            return false;
        };
        await model.RunCommand.ExecuteAsync(null);
        check(reviewed && calls == 3, "Shortcut review shows per-host expansion without sending anything");
        Toggle(MaintenanceTask.Logs);
        model.Range = model.Ranges[3];
        model.From = "bad date";
        reject(() => model.Capture(), "Invalid custom log interval cannot silently become a default range");
        model.Range = model.Ranges[2];
        model.PlanName = "Named fixture";
        await model.SavePlanCommand.ExecuteAsync(null);
        check(model.Plans.Length == 1 && model.Plans[0].Options.Tasks.SequenceEqual([MaintenanceTask.Logs]), "Named plan retains only the explicitly selected task set");
        Toggle(MaintenanceTask.Restart);
        model.Plan = model.Plans[0];
        check(model.ShowTime && model.ShowPackage && model.Capture().Tasks.SequenceEqual([MaintenanceTask.Logs]),
            "Applying a plan updates the dynamic form without starting a run");
        await model.HistoryCommand.ExecuteAsync(null);
        check(model.HistoryVisible && model.HistoryText.Length > 0 && !model.HistoryText.Contains(first.Host, StringComparison.Ordinal),
            "Preview history contains only local aggregate data");
        var folder = Path.Combine(root, "maintenance-ui");
        var store = new MaintenanceStore(folder);
        var stale = new MaintenanceStore(folder);
        store.Read();
        stale.Read();
        var preferences = new MaintenancePreferences { Plans = model.Plans };
        store.Save(preferences);
        check(new MaintenanceStore(folder).Read().Plans.Single().Options.Tasks.SequenceEqual([MaintenanceTask.Logs]),
            "Maintenance preferences round-trip through the isolated config directory");
        bool protectedSettings = false;
        try { stale.Save(new()); }
        catch (InvalidOperationException) { protectedSettings = true; }
        check(protectedSettings, "Stale preferences cannot overwrite another instance");
        reject(() => store.Save(preferences with { Plans = [model.Plans[0], model.Plans[0]] }), "Duplicate plan names are rejected");
        var summary = MaintenanceSummary.Create(model.Results.Select(row => row.Result).ToArray());
        store.Append(summary);
        string contents = string.Join("", Directory.GetFiles(folder, "*.json", SearchOption.AllDirectories).Select(File.ReadAllText));
        check(store.History().Length == 1 && !new[] { first.Name, first.Secret, first.Host, quick.Command, "example" }.Any(contents.Contains)
            && !Directory.EnumerateFiles(folder, "*.tmp", SearchOption.AllDirectories).Any(),
            "Settings and history exclude host, password, command and raw output and leave no temp files");
    }

    /// <summary>核对完成时刻、日志分级、逐项输出与返回整批日志。</summary>
    /// <param name="model">已完成成功与失败任务的离线会话。</param>
    /// <param name="check">回归断言。</param>
    static void CheckLog(MaintenanceWindowModel model, Action<bool, string> check)
    {
        string overview = model.Detail;
        var first = model.Results[0];
        var second = model.Results[1];
        check(!model.HasSelection && overview.Contains($"[ Error ] {first.Time} : {first.Name}", StringComparison.Ordinal) &&
            overview.Contains($"[ Info ] {second.Time} : {second.Name}", StringComparison.Ordinal) &&
            overview.IndexOf(first.Summary, StringComparison.Ordinal) < overview.IndexOf(second.Summary, StringComparison.Ordinal),
            "Batch log uses the home severity markers and the completion time of each result");
        var time = new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero);
        var result = first.Result with { CompletedAt = time };
        foreach (var state in new[] { "unknown", "skipped", "canceled" })
        {
            var row = new MaintenanceResultRow(result with { Status = state, Output = "first\n  second" });
            check(row.Summary.StartsWith("[ Warn ] 03:04:05 : ", StringComparison.Ordinal) &&
                row.Detail.StartsWith("[ Warn ] 03:04:05 : ", StringComparison.Ordinal) &&
                row.Detail.EndsWith("first\n  second", StringComparison.Ordinal), $"Stable time and multiline output for {state}");
        }
        model.Selected = second;
        check(model.HasSelection && model.Detail.EndsWith("example", StringComparison.Ordinal) &&
            !model.Detail.Contains(first.Name, StringComparison.Ordinal) && !model.Detail.Contains(first.Result.Step.Host.Secret, StringComparison.Ordinal),
            "Selecting a row isolates its output and does not stringify credentials");
        model.ShowLogCommand.Execute(null);
        check(!model.HasSelection && model.Detail == overview, "Returning to the batch log preserves the original timestamps");
    }
}
