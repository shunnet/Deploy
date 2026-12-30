using Snet.Deploy;

/// <summary>在临时目录检查托盘偏好、配置备份及进程唤醒，不操作真实启动项或正式工作台。</summary>
internal static class TrayPreferenceChecks
{
    /// <summary>在隔离的工作台检查进程内测试保存、重启、注册失败回退和预览隔离。</summary>
    /// <param name="options">测试入口在临时目录构造的正常启动参数。</param>
    /// <param name="require">记录检查结果或抛出异常的回调。</param>
    /// <returns>工作台状态检查完成的任务。</returns>
    internal static async Task CheckWorkspaceAsync(StartupOptions options, Action<bool, string> require)
    {
        if (System.Windows.Application.Current is App || !File.Exists(Config.FileName))
            throw new InvalidOperationException("Tray checks require the isolated test application with a seeded server list.");
        string file = Path.Combine(Config.Root, "workbench.json");
        var imported = new TrayPreferences { StartWithWindows = true, NotifyReconnect = false };
        await new WorkbenchPreferences { TraySettings = imported }.SaveAsync(file, CancellationToken.None);
        var desired = imported with { StartWithWindows = false, StartHidden = true, Notifications = false };
        using (var model = new MainWindowModel(new DesktopDialogs(), options))
        {
            await model.WorkspaceReady;
            require(model.TraySettings is { StartWithWindows: false, NotifyReconnect: false },
                "restoring portable tray preferences never grants startup registration");
            int updates = 0;
            model.PropertyChanged += (_, change) => { if (change.PropertyName == nameof(model.TraySettings)) updates++; };
            var save = model.UpdateTraySettingsAsync(desired);
            require(!model.CanClose(out var pending) && pending != null, "closing waits for pending tray changes");
            await save;
            require(await pending! && updates == 1 && model.TraySettings == desired, "tray changes notify once and flush before close");
        }
        using (var restored = new MainWindowModel(new DesktopDialogs(), options))
        {
            await restored.WorkspaceReady;
            require(restored.TraySettings == desired, "tray settings restored after workbench restart");
            bool failed = false;
            try { await restored.UpdateTraySettingsAsync(desired with { StartWithWindows = true }); }
            catch (IOException) { failed = true; }
            var disk = await WorkbenchPreferences.LoadAsync(file, CancellationToken.None);
            require(failed && restored.TraySettings == desired && disk.TraySettings == desired,
                "unavailable Windows startup reverts both memory and saved settings");
            using (File.Open(file, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                failed = false;
                try { await restored.UpdateTraySettingsAsync(desired with { CloseToTray = false }); }
                catch (IOException) { failed = true; }
                require(failed && restored.TraySettings == desired, "busy workbench file rolls back tray changes");
            }
            await restored.UpdateTraySettingsAsync(desired with { StartHidden = false });
            require(await restored.FlushPreferencesAsync(), "later tray updates recover after a write conflict");
        }
        var previous = await File.ReadAllBytesAsync(file);
        using var preview = new MainWindowModel(new DesktopDialogs(), new StartupOptions(true, false, ["--empty"]));
        await preview.UpdateTraySettingsAsync(imported);
        var after = await File.ReadAllBytesAsync(file);
        require(preview.TraySettings == imported && previous.SequenceEqual(after), "preview updates only the in-memory tray preferences");
    }

    /// <summary>验证旧版默认值、完整偏好往返、异常输入及单实例事件隔离。</summary>
    /// <param name="root">测试入口分配的独立工作区。</param>
    /// <param name="require">记录测试结果并在失败时终止检查的断言。</param>
    /// <returns>所有异步检查完成的任务。</returns>
    internal static async Task RunAsync(string root, Action<bool, string> require)
    {
        var token = CancellationToken.None;
        string source = Directory.CreateDirectory(Path.Combine(root, "tray source")).FullName;
        string target = Directory.CreateDirectory(Path.Combine(root, "tray restored")).FullName;
        string file = Path.Combine(source, "workbench.json");
        string backup = Path.Combine(root, "tray.snetbackup");
        await File.WriteAllTextAsync(file, """{"ParallelLimit":6}""");
        var legacy = await WorkbenchPreferences.LoadAsync(file, token);
        require(legacy.ParallelLimit == 6 && legacy.TraySettings is
        {
            CloseToTray: true, MinimizeToTray: false, StartWithWindows: false, StartHidden: false,
            Notifications: true, NotifyDeploymentSuccess: true, NotifyDeploymentFailure: true, NotifyTransfer: true,
            NotifyDisconnect: true, NotifyReconnect: true, DynamicIcon: true, SingleInstance: true
        }, "legacy workbench has tray defaults and no automatic startup");
        var changed = new TrayPreferences
        {
            CloseToTray = false, MinimizeToTray = true, StartWithWindows = true, StartHidden = true,
            Notifications = false, NotifyDeploymentSuccess = false, NotifyDeploymentFailure = false, NotifyTransfer = false,
            NotifyDisconnect = false, NotifyReconnect = false, DynamicIcon = false, SingleInstance = false
        };
        await (legacy with { TraySettings = changed }).SaveAsync(file, token);
        await WorkspaceBackup.ExportAsync(source, backup, token);
        var plan = await WorkspaceBackup.ReadAsync(backup, token);
        await WorkspaceBackup.RestoreAsync(target, plan, token);
        var restored = await WorkbenchPreferences.LoadAsync(Path.Combine(target, "workbench.json"), token);
        require(restored.ParallelLimit == 6 && restored.TraySettings == changed, "tray preferences survive encrypted workspace backup");
        require(new WindowsStartup(source).Command == $"\"{Path.Combine(source, "Snet.Deploy.exe")}\"",
            "Windows startup command quotes the local application host");

        using (var first = new DesktopInstance(source))
        {
            using var duplicate = new DesktopInstance(source.ToUpperInvariant() + Path.DirectorySeparatorChar);
            using var isolated = new DesktopInstance(target);
            require(!await first.WakeExistingAsync(file) && !await duplicate.WakeExistingAsync(file),
                "disabled single-instance setting allows another window");
            await legacy.SaveAsync(file, token);
            require(!await isolated.WakeExistingAsync(file), "different installation directories are isolated");
            require(await duplicate.WakeExistingAsync(file), "concurrent launch requests activation during startup");
            var activation = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            first.Listen(() => activation.TrySetResult());
            await activation.Task.WaitAsync(TimeSpan.FromSeconds(5));
            require(activation.Task.IsCompletedSuccessfully, "primary instance receives the pending activation");
        }
        using var reopened = new DesktopInstance(source);
        require(!await reopened.WakeExistingAsync(file), "closing workbench releases the single-instance handle");
        await File.WriteAllTextAsync(file, """{"TraySettings":null}""");
        bool rejected = false;
        try { await WorkbenchPreferences.LoadAsync(file, token); }
        catch (InvalidDataException) { rejected = true; }
        require(rejected, "invalid tray preferences rejected");
        using var damaged = new DesktopInstance(source);
        require(await damaged.WakeExistingAsync(file), "damaged preferences keep default single-instance protection");
    }
}
