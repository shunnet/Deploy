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
            var buttons = controls.OfType<Ui.Button>().Where(button => button.IsVisible).ToArray();
            string actual = string.Concat(buttons.Select(button => button.Command == editor.MoveUpCommand ? "U" :
                button.Command == editor.MoveDownCommand ? "D" : "?"));
            Require(actual == directions[i], $"Order buttons on row {i}: expected '{directions[i]}', got '{actual}'");
        }
    }

    /// <summary>验证真实搜索框、密钥控件和部署次序，同时模拟异步写入以验证关窗保护。</summary>
    /// <param name="owner">离线预览窗口。</param>
    /// <param name="profiles">按目录顺序排列的演示包。</param>
    /// <returns>服务器编辑交互回归任务。</returns>
    static async Task CheckServerAsync(MainWindow owner, PackageProfile[] profiles)
    {
        // 只修改此次测试的副本，同时覆盖自动版本、固定版本和没有监听地址的短行。
        profiles[1] = profiles[1] with { Settings = profiles[1].Settings with { ReleaseVersion = "" } };
        var target = new Target { Name = "Local", Project = "Test", Host = "localhost", PackageIds = [profiles[1].Id, profiles[0].Id] };
        Target? pending = null;
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var editor = new ServerEditorViewModel(target, false, profiles, value => { pending = value; return completion.Task; }, () => null);
        var dialog = new WorkspaceDialog(owner, editor.Title, 1040, 576, editor);
        dialog.Accept.Command = editor.SaveCommand;
        try
        {
            dialog.Show();
            await Dispatcher.Yield(DispatcherPriority.ContextIdle);
            var view = PreviewChecks.Descendants(dialog).OfType<ServerEditor>().Single();
            Require(!editor.TestCommand.CanExecute(null), "SSH must be unavailable in preview");
            Require(editor.Choices[0].Package.Id == profiles[1].Id, "Restore per-host package order");
            CheckOrderButtons(view, editor, "D", "U", "");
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
                PreviewChecks.CheckFieldIcons(view.ConnectionPanel, useKey ? 9 : 8);
                Require(PreviewChecks.Descendants(view.ConnectionPanel).OfType<FilePicker>().Any(input => input.IsVisible) == useKey,
                    "Private key picker visibility");
            }
            editor.Connection.PortText = "7foo";
            await editor.SaveCommand.ExecuteAsync(null);
            Require(pending == null && editor.Error.Length > 0, "Invalid SSH port");
            editor.Connection.PortText = "22";
            var saving = editor.SaveCommand.ExecuteAsync(null);
            Require(editor.IsSaving && !dialog.Body.IsEnabled && !dialog.CancelButton.IsEnabled, "Editor not locked during save");
            dialog.UpdateLayout();
            PreviewChecks.CheckDialogEdges(dialog);
            Require(pending?.PackageIds.SequenceEqual([profiles[0].Id, profiles[1].Id]) == true, "Filtered selection lost hidden packages");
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

    /// <summary>报告首个不符合预期的编辑行为。</summary>
    /// <param name="passed">断言结果。</param>
    /// <param name="message">失败时的诊断，不包含连接凭据。</param>
    static void Require(bool passed, string message)
    {
        if (!passed)
            throw new InvalidOperationException(message);
    }
}
