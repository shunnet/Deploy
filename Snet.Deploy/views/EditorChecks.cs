using System.Windows.Threading;
using Snet.Windows.Controls.combobox;
using Snet.Windows.Controls.property.wpf;

namespace Snet.Deploy;

/// <summary>仅在显式离线冒烟测试中加载真实 WPF 编辑器，保存回调始终停留在内存。</summary>
internal static class EditorChecks
{
    /// <summary>用演示包副本执行编辑、认证方式切换和保存期间的窗口交互。</summary>
    /// <param name="window">当前离线预览窗口。</param>
    /// <param name="model">仅用于读取演示包目录的工作台。</param>
    /// <returns>所有编辑器回归检查完成的任务。</returns>
    public static async Task RunAsync(MainWindow window, MainWindowModel model)
    {
        if (model.FirstRun)
            return;
        var profiles = model.PackageRows.Select(row => row.Package).ToArray();
        Require(profiles.Length >= 3, "Expected three offline packages");
        await CheckPackageAsync(window, profiles[0]);
        await CheckServerAsync(window, profiles);
    }

    /// <summary>确认只修改首个端点，清空首项后后续地址正常提升，注释和引号均保留。</summary>
    /// <param name="editor">当前离线编辑副本。</param>
    static void CheckEndpoints(PackageEditorViewModel editor)
    {
        foreach (var wrapper in new[] { "{0}", "'{0}'", "Environment= \"{0}\"", "Environment= '{0}'", "Environment = '{0}'" })
        {
            string format = "# Note\r\n" + wrapper + "\r\nNO_PROXY=localhost";
            editor.Publish.EnvironmentText = string.Format(format, "ASPNETCORE_URLS=http://127.0.0.1:7070;https://localhost:443");
            Require(editor.Connection.StartPort == "7070", "Read URL " + wrapper);
            editor.Connection.StartPort = "7071";
            Require(editor.Publish.EnvironmentText == string.Format(format, "ASPNETCORE_URLS=http://127.0.0.1:7071;https://localhost:443"), "Edit URL " + wrapper);
            editor.Connection.StartIp = "";
            editor.Connection.StartPort = "";
            Require(editor.Publish.EnvironmentText == string.Format(format, "ASPNETCORE_URLS=https://localhost:443") &&
                editor.Connection.StartPort == "443", "Promote URL " + wrapper);
        }
    }

    /// <summary>校验下拉框、整段服务编辑、手动覆盖及恢复自动识别。</summary>
    /// <param name="owner">离线预览窗口。</param>
    /// <param name="profile">具有有效入口的演示包。</param>
    /// <returns>部署包交互回归任务。</returns>
    static async Task CheckPackageAsync(MainWindow owner, PackageProfile profile)
    {
        string project = Path.Combine(Path.GetTempPath(), $"Editor{Guid.NewGuid():N}.csproj");
        bool saved = false;
        var editor = new PackageEditorViewModel(profile, _ => { saved = true; return Task.CompletedTask; });
        var dialog = new WorkspaceDialog(owner, editor.Title, 1100, 690, editor);
        dialog.Accept.Command = editor.SaveCommand;
        try
        {
            dialog.Show();
            await Dispatcher.Yield(DispatcherPriority.ContextIdle);
            var view = PreviewChecks.Descendants(dialog).OfType<PackageEditor>().Single();
            Require(view.NetPicker.SelectedItem as string == profile.Settings.Net.ToString(), "Initial framework");
            editor.ManualSource = true;
            view.NetPicker.SetCurrentValue(ComboBoxControl.SelectedItemProperty, "10");
            Require(editor.Publish.Net == 10, "Framework dropdown");
            editor.Publish.NetText = "invalid";
            await editor.SaveCommand.ExecuteAsync(null);
            Require(!saved && editor.Error.Length != 0, "Invalid framework saved the previous value");
            editor.Publish.Net = 11;
            CheckEndpoints(editor);
            editor.Publish.UserService = false;
            editor.UnitCommand.Execute(null);
            editor.UnitText = editor.UnitText.Replace("multi-user.target", "default.target");
            editor.UnitCommand.Execute(null);
            Require(editor.Publish.UserService && !editor.UnitText.Contains("User=deploy"), "User service from WantedBy");
            editor.UnitCommand.Execute(null);
            editor.UnitText = editor.UnitText.Replace("default.target", "multi-user.target");
            editor.UnitCommand.Execute(null);
            Require(!editor.Publish.UserService && editor.UnitText.Contains("User=deploy"), "System service from WantedBy");

            // 在识别防抖期间切换手动模式。随后等待窗口跨过防抖期，再检查未被旧结果覆盖。
            await File.WriteAllTextAsync(project, "<Project><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>");
            editor.Connection.Source = project;
            editor.ManualSource = false;
            Require(editor.IsDetecting, "Detection did not start");
            editor.ManualSource = true;
            editor.Publish.Entry = "Mine.dll";
            editor.Publish.Net = 8;
            editor.Publish.ReleaseVersion = "manual";
            await Task.Delay(400);
            Require(editor.Publish.Entry == "Mine.dll" && editor.Publish.Net == 8 && editor.Publish.ReleaseVersion == "manual" &&
                editor.ManualSource && !editor.IsDetecting, "Obsolete detection replaced manual data");
            editor.ManualSource = false;
            await WaitForDetectionAsync(editor);
            Require(editor.Publish.Entry == Path.ChangeExtension(Path.GetFileName(project), ".dll") && editor.Publish.Net == 10 &&
                !editor.ManualSource && !editor.IsDetecting, "Restore automatic detection");
            editor.Connection.Source = "";
            await WaitForDetectionAsync(editor);
            Require(editor.ManualSource && editor.Error.Length != 0, "Missing source enables manual fallback");
            editor.Connection.Source = project;
            await WaitForDetectionAsync(editor);
            Require(!editor.ManualSource && editor.Publish.Entry.Length != 0 && editor.Error.Length == 0, "Retry after replacing missing source");
        }
        finally
        {
            dialog.Close();
            File.Delete(project);
        }
    }

    /// <summary>等待实际后台识别完成，避免以机器速度判断测试结果。</summary>
    /// <param name="editor">待识别来源的部署包编辑器。</param>
    /// <returns>返回 UI 线程后完成的等待任务。</returns>
    static async Task WaitForDetectionAsync(PackageEditorViewModel editor)
    {
        for (int i = 0; i < 100 && editor.IsDetecting; i++)
            await Task.Delay(50);
        Require(!editor.IsDetecting, "Source detection timed out");
    }

    /// <summary>核对排序方向、版本列右边缘及版本图标、文字和开关在整行中的垂直居中。</summary>
    /// <param name="view">服务器编辑器。</param>
    /// <param name="editor">提供部署次序及排序命令的编辑副本。</param>
    /// <param name="directions">各行预期显示的方向，U 表示上移，D 表示下移。</param>
    static void CheckOrderButtons(ServerEditor view, ServerEditorViewModel editor, params string[] directions)
    {
        view.UpdateLayout();
        Require(view.Packages.Items.Count == directions.Length, "Unexpected package count");
        double? versionEdge = null;
        for (int i = 0; i < directions.Length; i++)
        {
            var row = (FrameworkElement)view.Packages.ItemContainerGenerator.ContainerFromIndex(i);
            PreviewChecks.CheckPackageRow(row);
            var controls = PreviewChecks.Descendants(row).OfType<FrameworkElement>().ToArray();
            var choice = (PackageChoice)row.DataContext;
            var toggle = controls.OfType<Ui.ToggleSwitch>().Single();
            Require(toggle.IsChecked == choice.Selected, "Package toggle out of sync");
            var version = controls.Single(item => item.Name == "PackageVersion");
            var icon = controls.Single(item => item.Name == "VersionIcon");
            foreach (var item in new[] { version, icon, toggle })
            {
                double center = item.TranslatePoint(new Point(0, item.ActualHeight / 2), row).Y;
                Require(item.IsVisible && Math.Abs(center - row.ActualHeight / 2) <= 1,
                    $"Package row {i}: {item.Name} center {center} / {row.ActualHeight}");
            }
            double edge = version.TranslatePoint(new Point(version.ActualWidth, 0), view).X;
            versionEdge ??= edge;
            Require(Math.Abs(versionEdge.Value - edge) < 1, "Package versions are not aligned");
            var gear = controls.OfType<Ui.Button>().Single(button => button.Command == editor.EditOverrideCommand);
            Require(gear.IsVisible == choice.Selected && ReferenceEquals(gear.CommandParameter, choice), "Override action target");
            var buttons = controls.OfType<Ui.Button>().Where(button => button.IsVisible && button != gear).ToArray();
            string actual = string.Concat(buttons.Select(button => button.Command == editor.MoveUpCommand ? "U" :
                button.Command == editor.MoveDownCommand ? "D" : "?"));
            Require(actual == directions[i], $"Order buttons on row {i}: expected '{directions[i]}', got '{actual}'");
        }
    }

    /// <summary>通过行内齿轮实际打开嵌套弹窗，验证应用、取消、恢复继承和小窗口滚动。</summary>
    /// <param name="owner">父服务器窗口。</param>
    /// <param name="view">已加载包列表的编辑器。</param>
    /// <param name="choice">默认勾选的第一个包。</param>
    /// <returns>模态编辑与截图检查任务。</returns>
    static async Task CheckOverrideAsync(WorkspaceDialog owner, ServerEditor view, PackageChoice choice)
    {
        var gear = PreviewChecks.Descendants(view.Packages).OfType<Ui.Button>()
            .Single(item => item.Name == "OverrideButton" && ReferenceEquals(item.CommandParameter, choice));
        var shared = choice.Package.Settings;
        var edit = owner.Dispatcher.InvokeAsync(async () =>
        {
            var dialog = owner.OwnedWindows.OfType<WorkspaceDialog>().Single();
            try
            {
                var editor = (PackageOverrideEditorViewModel)dialog.DataContext;
                var controls = PreviewChecks.Descendants(dialog).OfType<PackageOverrideEditor>().Single();
                var buttons = PreviewChecks.Descendants(controls).OfType<Ui.Button>().ToArray();
                var port = PreviewChecks.Descendants(controls).OfType<TextBoxEx>().Single(input => input.DataContext == editor.ListenPort);
                Require(port.IsReadOnly && port.Text == "7010", "Inherited listen port");
                buttons.Single(button => button.Command == editor.ListenPort.ToggleCommand).Command.Execute(null);
                Require(!port.IsReadOnly, "Listen port override disabled");
                port.SetCurrentValue(TextBoxEx.TextProperty, "9999");
                buttons.Single(button => button.Command == editor.Variables.ToggleCommand).Command.Execute(null);
                controls.EnvironmentEditor.SetCurrentValue(TextBoxEx.TextProperty, "NO_PROXY=localhost\r\nCUDA_VISIBLE_DEVICES=1");
                editor.Enable.ToggleCommand.Execute(null);
                var toggle = PreviewChecks.Descendants(controls).OfType<Ui.ToggleSwitch>().Single(input => input.DataContext == editor.Enable);
                toggle.SetCurrentValue(Ui.ToggleSwitch.IsCheckedProperty, false);
                // 等待开关的皮肤动画结束，截图显示真实的关闭状态。
                await Task.Delay(350);
                Require(editor.HealthUrl.Value == "http://127.0.0.1:9999/health", "Inherited health port");
                var fields = buttons.Where(button => button.Name == "OverrideToggle").ToArray();
                Require(fields.Length == 9, "Missing package override labels");
                foreach (var field in fields)
                {
                    var label = PreviewChecks.Descendants(field).OfType<FrameworkElement>().Single(element => element.Name == "FieldLabel");
                    var center = label.TranslatePoint(new Point(0, label.ActualHeight / 2), field).Y;
                    Require(Math.Abs(center - field.ActualHeight / 2) <= 1, "Override field misaligned: " + field.ToolTip);
                    Require(!string.IsNullOrEmpty(System.Windows.Automation.AutomationProperties.GetName(field)), "Missing override action name");
                }
                double heading = controls.PackageTitle.TranslatePoint(new Point(0, controls.PackageTitle.ActualHeight / 2), controls.ResetButton).Y;
                Require(Math.Abs(heading - controls.ResetButton.ActualHeight / 2) <= 1, "Override title and restore button misaligned");
                PreviewChecks.CheckDialogEdges(dialog);
                PreviewChecks.Capture(dialog, "server-override.png");
                dialog.Width = dialog.MinWidth;
                dialog.Height = dialog.MinHeight;
                await Dispatcher.Yield(DispatcherPriority.ContextIdle);
                PreviewChecks.CheckDialogEdges(dialog);
                var scroll = PreviewChecks.Descendants(controls).OfType<Ui.DynamicScrollViewer>().Single(item => item.Name == "OverrideScroll");
                Require(scroll.ViewportHeight > 0 && scroll.ComputedVerticalScrollBarVisibility == Visibility.Visible, "Override fields clipped");
                PreviewChecks.Capture(dialog, "server-override-small.png");
                controls.EnvironmentEditor.BringIntoView();
                await Dispatcher.Yield(DispatcherPriority.ContextIdle);
                Require(controls.EnvironmentEditor.ActualWidth > 180 && !controls.EnvironmentEditor.IsReadOnly, "Override environment field unavailable");
                PreviewChecks.Capture(dialog, "server-override-environment-small.png");
                dialog.Accept.Command.Execute(null);
                Require(!dialog.IsVisible, "Override did not apply: " + editor.Error);
            }
            finally { if (dialog.IsVisible) dialog.Close(); }
        }, DispatcherPriority.ContextIdle);
        gear.Command.Execute(choice);
        await edit.Task.Unwrap();
        Require(choice.Override is { ListenPort: 9999, ListenHost: null, EnvironmentLines: "NO_PROXY=localhost\nCUDA_VISIBLE_DEVICES=1", Enable: false }
            && choice.EffectivePackage.Settings.ListenUrl == "http://0.0.0.0:9999" && shared.ListenUrl == "http://0.0.0.0:7010", "Override isolation");

        var cancel = owner.Dispatcher.InvokeAsync(() =>
        {
            var dialog = owner.OwnedWindows.OfType<WorkspaceDialog>().Single();
            try
            {
                var editor = (PackageOverrideEditorViewModel)dialog.DataContext;
                Require(editor.ListenPort.IsCustom && editor.ListenPort.Value == "9999", "Override did not reopen");
                editor.ListenPort.Value = "65536";
                dialog.Accept.Command.Execute(null);
                Require(dialog.IsVisible && editor.Error.Length > 0, "Invalid override port accepted");
                editor.ResetCommand.Execute(null);
                Require(!editor.ListenPort.IsCustom && editor.ListenPort.Value == "7010" && !editor.Enable.IsCustom && editor.Error == "", "Restore package defaults");
            }
            finally { if (dialog.IsVisible) dialog.Close(); }
        }, DispatcherPriority.ContextIdle);
        gear.Command.Execute(choice);
        await cancel;
        Require(choice.Override?.ListenPort == 9999, "Cancelled reset changed server draft");
        PreviewChecks.Capture(owner, "server-custom.png");
    }

    /// <summary>验证真实搜索框、密钥控件和部署次序，同时模拟异步写入以验证关窗保护。</summary>
    /// <param name="owner">离线预览窗口。</param>
    /// <param name="profiles">按目录顺序排列的演示包。</param>
    /// <returns>服务器编辑交互回归任务。</returns>
    static async Task CheckServerAsync(MainWindow owner, PackageProfile[] profiles)
    {
        // 只修改此次测试的副本，同时覆盖自动版本、固定版本和没有监听地址的短行。
        profiles[1] = profiles[1] with { Settings = profiles[1].Settings with { ReleaseVersion = "", HealthUrl = "http://127.0.0.1:7010/health" } };
        var target = new Target { Name = "Local", Project = "Test", GroupPath = "Line/Camera", Host = "localhost",
            Secret = "test-login", SudoPassword = "test-sudo", Pin = "old-endpoint", PackageIds = [profiles[1].Id, profiles[0].Id] };
        Target? pending = null;
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var editor = new ServerEditorViewModel(target, false, profiles, value => { pending = value; return completion.Task; }, () => null,
            locations: [new("Plant", "Zone/Station"), new("Test", "Spare")]);
        var dialog = new WorkspaceDialog(owner, editor.Title, 1040, 576, editor);
        dialog.Accept.Command = editor.SaveCommand;
        try
        {
            dialog.Show();
            await Dispatcher.Yield(DispatcherPriority.ContextIdle);
            var view = PreviewChecks.Descendants(dialog).OfType<ServerEditor>().Single();
            await CheckLocationsAsync(view, editor.Connection);
            Require(!editor.TestCommand.CanExecute(null), "SSH must be unavailable in preview");
            Require(editor.Choices[0].Package.Id == profiles[1].Id, "Restore per-host package order");
            CheckOrderButtons(view, editor, "D", "U", "");
            await CheckOverrideAsync(dialog, view, editor.Choices[0]);
            editor.Choices[1].Selected = false;
            // 等待开关过渡完成，截图中的滑块位置应与勾选数一致。
            await Task.Delay(350);
            CheckOrderButtons(view, editor, "", "", "");
            PreviewChecks.Capture(dialog, "server-single.png");
            editor.Choices[1].Selected = true;
            editor.Choices[2].Selected = true;
            await Task.Delay(350);
            CheckOrderButtons(view, editor, "D", "UD", "U");
            PreviewChecks.Capture(dialog, "server-order.png");
            editor.Choices[2].Selected = false;
            editor.MoveDownCommand.Execute(editor.Choices[0]);
            await Dispatcher.Yield(DispatcherPriority.ContextIdle);
            CheckOrderButtons(view, editor, "D", "U", "");
            Require(editor.Choices[0].Package.Id == profiles[0].Id, "Reorder packages");
            view.PackageSearch.Focus();
            view.PackageSearch.SelectedText = profiles[1].Settings.Service;
            await Dispatcher.Yield(DispatcherPriority.ContextIdle);
            Require(view.Packages.Items.Count == 1 && editor.Search == profiles[1].Settings.Service, "Live filtering before focus changes");
            CheckOrderButtons(view, editor, "");
            foreach (bool useKey in new[] { true, false })
            {
                editor.Connection.UsePrivateKey = useKey;
                await Dispatcher.Yield(DispatcherPriority.ContextIdle);
                PreviewChecks.CheckFieldIcons(view.ConnectionPanel, useKey ? 11 : 10);
                Require(PreviewChecks.Descendants(view.ConnectionPanel).OfType<FilePicker>().Any(input => input.IsVisible) == useKey,
                    "Private key picker visibility");
            }
            editor.Connection.PortText = "7foo";
            await editor.SaveCommand.ExecuteAsync(null);
            Require(pending == null && editor.Error.Length > 0, "Invalid SSH port");
            editor.Connection.PortText = "2222";
            var fields = PreviewChecks.Descendants(view.ConnectionPanel).OfType<System.Windows.Controls.ComboBox>().ToArray();
            EnterText(fields[0], "新项目");
            EnterText(fields[1], "Workshop / Line 1");
            editor.Connection.Tags = "GPU, A，a";
            var saving = editor.SaveCommand.ExecuteAsync(null);
            Require(pending is { Port: 2222, Pin: "", SshVerified: false } && pending.Secret == target.Secret &&
                pending.SudoPassword == target.SudoPassword, "Edit SSH port without clearing credentials or trusting the previous endpoint");
            Require(pending?.Project == "新项目" && pending.GroupPath == "Workshop/Line 1" && pending.Tags.SequenceEqual(["GPU", "A"]),
                "Server grouping and normalized labels");
            Require(editor.IsSaving && !dialog.Body.IsEnabled && !dialog.CancelButton.IsEnabled, "Editor not locked during save");
            dialog.UpdateLayout();
            PreviewChecks.CheckDialogEdges(dialog);
            Require(pending?.PackageIds.SequenceEqual([profiles[0].Id, profiles[1].Id]) == true, "Filtered selection lost hidden packages");
            Require(pending?.PackageOverrides[profiles[1].Id].ListenPort == 9999 && target.PackageOverrides.Count == 0, "Override lost after reordering");
            dialog.Close();
            Require(dialog.IsVisible, "Window closed during save");
            completion.SetResult();
            await saving;
            Require(!editor.IsSaving && dialog.Body.IsEnabled && dialog.CancelButton.IsEnabled, "Editor not restored after save");
        }
        finally
        {
            completion.TrySetResult();
            if (editor.SaveCommand.ExecutionTask != null)
                await editor.SaveCommand.ExecutionTask;
            dialog.Close();
        }
    }

    /// <summary>通过控件实际的文本编辑区替换内容，保留目标绑定。</summary>
    /// <param name="box">Snet 属性面板创建的可编辑选择器。</param>
    /// <param name="text">用户输入或粘贴的新文本。</param>
    static void EnterText(System.Windows.Controls.ComboBox box, string text)
    {
        var input = (System.Windows.Controls.TextBox)box.Template.FindName("PART_EditableTextBox", box);
        input.Focus();
        input.SelectAll();
        input.SelectedText = text;
    }

    /// <summary>验证项目和分组可分别选择与输入，切换项目不会串用上下文。</summary>
    /// <param name="view">服务器编辑视图。</param>
    /// <param name="settings">仅供测试的编辑副本。</param>
    /// <returns>绑定和下拉弹窗验证任务。</returns>
    static async Task CheckLocationsAsync(ServerEditor view, ConnectionSettings settings)
    {
        var fields = PreviewChecks.Descendants(view.ConnectionPanel).OfType<System.Windows.Controls.ComboBox>().ToArray();
        Require(fields.Length == 2 && fields.All(box => box.IsEditable && !box.IsReadOnly && box.IsVisible &&
            box.Template.FindName("PART_EditableTextBox", box) is System.Windows.Controls.TextBox { IsVisible: true }),
            "Project and group must both be editable");
        var project = fields[0];
        var path = fields[1];
        Require(project.Text == "Test" && path.Text == "Line/Camera" && path.Items.Cast<string>().SequenceEqual(["Line", "Line/Camera", "Spare"]),
            "Restore project and nested group");
        project.IsDropDownOpen = true;
        await MenuPreviewChecks.WaitAsync("Project dropdown", () => project.IsDropDownOpen &&
            project.ItemContainerGenerator.ContainerFromIndex(0) is FrameworkElement { IsVisible: true, ActualHeight: > 0 },
            () => $"open={project.IsDropDownOpen}, items={project.Items.Count}");
        project.SelectedItem = "Plant";
        project.IsDropDownOpen = false;
        await MenuPreviewChecks.WaitAsync("Project dropdown close", () => !project.IsDropDownOpen &&
            project.ItemContainerGenerator.ContainerFromIndex(0) is not FrameworkElement { IsVisible: true },
            () => $"open={project.IsDropDownOpen}");
        Require(settings.Project == "Plant" && path.Text == "" && path.Items.Cast<string>().SequenceEqual(["Zone", "Zone/Station"]),
            "Project selection did not update available groups");
        path.SelectedItem = "Zone";
        Require(settings.GroupPath == "Zone", "Selected parent group");
        EnterText(path, "Zone/Backup");
        Require(settings.GroupPath == "Zone/Backup", "Type a new subgroup");
        project.SelectedItem = "Test";
        await Dispatcher.Yield(DispatcherPriority.ContextIdle);
        Require(path.Text == "Line/Camera", "Restore project-local group draft");
        EnterText(project, "Pla");
        Require(settings.Project == "Pla" && path.Items.Count == 0 && path.Text == "", "Preserve exact new project prefix");
        EnterText(project, "Plant");
        Require(path.Text == "Zone/Backup", "Restore a typed group");
        EnterText(path, "");
        Require(settings.GroupPath == "", "Clear group without forcing a choice");
        project.SelectedItem = "Test";
    }

    /// <summary>报告首个不符合预期的编辑行为。</summary>
    /// <param name="passed">断言结果。</param>
    /// <param name="message">失败时的诊断，不包含连接凭据。</param>
    static void Require(bool passed, string message)
    {
        if (!passed)
            throw new InvalidOperationException(message);
    }
}
