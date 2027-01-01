using System.Windows;
using Snet.Deploy;

/// <summary>在临时产物目录通过真实工作台命令验证分组、项目范围及重启后的设备定位。</summary>
internal static class ServerTreePersistenceChecks
{
    /// <summary>仅供独立检查进程使用。拒绝已有配置和非临时产物，禁止首次加载时触发用户旧配置迁移。</summary>
    public static void Run()
    {
        string relative = Path.GetRelativePath(Path.GetTempPath(), AppContext.BaseDirectory);
        if (Path.IsPathRooted(relative) || relative is "." or ".." || relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal)
            || Path.Exists(Config.Root))
            throw new InvalidOperationException("Build --tree-check into a fresh subdirectory of the system temporary folder.");

        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                app.Startup += async (_, _) =>
                {
                    try
                    {
                        await CheckAsync();
                        completion.TrySetResult();
                    }
                    catch (Exception error) { completion.TrySetException(error); }
                    finally { app.Shutdown(); }
                };
                app.Run();
            }
            catch (Exception error) { completion.TrySetException(error); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        completion.Task.WaitAsync(TimeSpan.FromSeconds(45)).GetAwaiter().GetResult();
        Require(thread.Join(TimeSpan.FromSeconds(5)), "Tree check dispatcher shut down");
    }

    /// <summary>检查独立场景，失败时输出可定位的操作说明。</summary>
    /// <param name="condition">检查结果。</param>
    /// <param name="description">场景名称。</param>
    static void Require(bool condition, string description)
    {
        if (!condition)
            throw new InvalidOperationException(description);
        Console.WriteLine("OK " + description);
    }

    /// <summary>从当前树的可见节点中定位目标，确保重建后不会复用过期命令。</summary>
    /// <param name="model">已完成加载的工作台。</param>
    /// <param name="path">项目内路径，空字符串表示根，斜杠表示未分组。</param>
    /// <returns>当前筛选项目下的唯一匹配节点。</returns>
    static ServerGroupNode Find(MainWindowModel model, string path) =>
        model.ServerEntries.OfType<ServerGroupNode>().Single(node => node.Location == new ServerGroupPath(model.Project.Key, path));

    /// <summary>模拟重命名并取消，验证操作不会覆盖同名节点或保存非法名称。</summary>
    /// <param name="model">当前测试工作台。</param>
    /// <param name="path">重命名的可见节点路径。</param>
    /// <param name="name">预期被拒绝的输入。</param>
    /// <returns>检查工作区及编辑状态的任务。</returns>
    static async Task RejectAsync(MainWindowModel model, string path, string name)
    {
        var original = await File.ReadAllBytesAsync(Config.FileName);
        var selected = model.Current;
        var node = Find(model, path);
        node.RenameCommand.Execute(null);
        Require(node.IsRenaming, "Rename starts on the requested tree node");
        node.RenameInput = name;
        await model.ApplyGroupCommand.ExecuteAsync(null);
        model.CancelGroupCommand.Execute(null);
        var after = await File.ReadAllBytesAsync(Config.FileName);
        Require(!node.IsRenaming && ReferenceEquals(selected, model.Current) && Find(model, path).Location == node.Location &&
            original.SequenceEqual(after), $"Rejected or cancelled rename preserves workspace and selection [{path}] [{name}]");
    }

    /// <summary>通过命令提交名称，并检查当前设备及活动部署包均得到保留。</summary>
    /// <param name="model">正在编辑的工作台。</param>
    /// <param name="path">待修改的节点。</param>
    /// <param name="name">目标名称。</param>
    /// <returns>工作台命令完成的任务。</returns>
    static async Task RenameAsync(MainWindowModel model, string path, string name)
    {
        var selected = model.Current;
        var node = Find(model, path);
        node.RenameCommand.Execute(null);
        Require(node.IsRenaming, "Edit node " + node.Title);
        node.RenameInput = name;
        await model.ApplyGroupCommand.ExecuteAsync(null);
        Require(!node.IsRenaming && ReferenceEquals(selected, model.Current) && ReferenceEquals(model.SelectedRow?.Server, selected) &&
            model.ActivePackage == "Worker", "Rename keeps the selected target instance and active package: " + name);
    }

    /// <summary>使用正常关闭流程等待工作台与树形偏好持久化，不依赖任意延迟。</summary>
    /// <param name="model">准备重载的工作台。</param>
    /// <returns>最后一轮偏好写入结束的任务。</returns>
    static async Task FlushAsync(MainWindowModel model)
    {
        if (!await model.FlushPreferencesAsync())
            throw new InvalidOperationException("Workspace preferences failed to save.");
        while (!model.CanClose(out var pending))
            if (pending == null || !await pending)
                throw new InvalidOperationException("Tree preferences failed to save.");
    }

    /// <summary>模拟其他任务结束时刷新整表，检查在线和离线菜单只在远程操作失效时关闭。</summary>
    /// <param name="model">仅含本地测试数据的工作台，检查过程中不执行任何服务命令。</param>
    static void CheckServerMenu(MainWindowModel model)
    {
        var row = model.SelectedRow ?? throw new InvalidOperationException("Missing selected server");
        var original = row.Server.State;
        try
        {
            row.Server.State = TargetState.Connected;
            row.MenuCommand.Execute(null);
            foreach (var item in model.Rows)
                item.Update();
            Require(row.MenuOpen && row.Actions.Any(action => action.Glyph == "play"),
                "Refreshing all rows keeps an online server menu open");

            row.Server.State = TargetState.Offline;
            row.Update();
            Require(!row.MenuOpen, "Disconnect closes a menu with stale remote actions");
            row.MenuCommand.Execute(null);
            var local = row.Actions.ToArray();
            foreach (var item in model.Rows)
                item.Update();
            row.Update();
            Require(row.MenuOpen && local.Any(action => action.Glyph == "pencil") && local.All(action => action.Glyph != "play") &&
                row.Actions.SequenceEqual(local, ReferenceEqualityComparer.Instance),
                "Repeated refresh keeps the offline menu and its local actions intact");

            row.Server.State = TargetState.Connected;
            row.Update();
            Require(row.MenuOpen && row.Actions.SequenceEqual(local, ReferenceEqualityComparer.Instance),
                "Reconnect keeps local commands in place until the next open");
            row.MenuOpen = false;
            row.MenuCommand.Execute(null);
            Require(row.MenuOpen && row.Actions.Any(action => action.Glyph == "play"),
                "Reopening after reconnect restores remote actions");
        }
        finally
        {
            row.MenuOpen = false;
            row.Server.State = original;
            row.Update();
        }
    }

    /// <summary>创建不含凭据、未建立连接的隔离数据。先落盘后加载，保证不会探测旧版工作区。</summary>
    /// <returns>所有编辑、重载及写入冲突检查完成的任务。</returns>
    static async Task CheckAsync()
    {
        var template = new Target { Name = "Hidden", Project = "Plant", Host = "127.0.0.1", Entry = "Monitor.dll",
            Source = Path.Combine(Config.Root, "Monitor.zip") };
        var monitor = PackageProfile.From(template, "Monitor");
        var worker = PackageProfile.From(template with { Service = "worker", Folder = "/opt/snet/worker", Entry = "Worker.dll",
            Source = Path.Combine(Config.Root, "Worker.zip") }, "Worker");
        template.PackageIds = [monitor.Id, worker.Id];
        Config.SaveWorkspace(Config.FileName,
            [template, template with { Name = "Selected", Host = "127.0.0.2" },
                template with { Name = "Nested", Host = "127.0.0.3", GroupPath = "Line/Station" },
                template with { Name = "Outside", Host = "127.0.0.4", Project = "Other" }],
            [monitor, worker], groups: [new("Plant", "Line/Spare")]);
        var options = new StartupOptions(false, false, []);
        await TrayPreferenceChecks.CheckWorkspaceAsync(options, Require);
        using (var model = new MainWindowModel(new DesktopDialogs(), options))
        {
            await model.WorkspaceReady;
            model.ToggleGroupsCommand.Execute(null);
            model.Project = model.Projects.Single(scope => scope.Key == "Plant");
            CheckServerMenu(model);
            model.Query = "Selected";
            Require(model.TreeMode && model.Rows.Count == 1 && model.Current?.Name == "Selected", "Search hides a second ungrouped device");
            model.ActivatePackageCommand.Execute(model.PackageRows.Single(choice => choice.Package.Id == worker.Id));
            await RejectAsync(model, "/", "Line");
            await RejectAsync(model, "/", "..");
            await RenameAsync(model, "/", "Cameras");
            Find(model, "Cameras").CreateCommand.Execute(null);
            Require(model.GroupInput == "Cameras/", "New subgroup starts at the selected parent");
            model.GroupInput += "Draft";
            await model.ApplyGroupCommand.ExecuteAsync(null);
            Require(model.Query == "" && Find(model, "Cameras/Draft").Members.Count == 0,
                "Creating a group during search reveals the new empty group");
            Find(model, "Cameras/Draft").EditCommand.Execute(null);
            model.GroupInput = "Line/Reserve";
            await model.ApplyGroupCommand.ExecuteAsync(null);
            Require(Find(model, "Line/Reserve").Members.Count == 0 && model.Current?.Name == "Selected",
                "Moving an empty group preserves the selected server");
            Require(model.Rows.Count == 3 && model.Rows.Count(row => row.Server.GroupPath == "Cameras") == 2 &&
                model.Rows.Single(row => row.Server.Name == "Nested").Server.GroupPath == "Line/Station",
                "Naming Ungrouped includes hidden siblings and preserves unrelated devices");
            await RenameAsync(model, "Line", "Area");
            await RejectAsync(model, "Area/Reserve", "Other/NewName");
            Require(Find(model, "Area/Station").Members.Single().Server.Name == "Nested" && Find(model, "Area/Spare").Members.Count == 0,
                "Renaming a parent updates both devices and explicitly empty subgroups");
            Find(model, "Area").ToggleCommand.Execute(null);
            await FlushAsync(model);
            await RejectAsync(model, "", "Other");
            await RejectAsync(model, "", "  ");
            // 模拟项目选择框在替换数据源期间把第一项“全部项目”同步写回的情况。
            model.PropertyChanged += (_, change) =>
            {
                if (change.PropertyName == nameof(model.Projects))
                    model.Project = model.Projects[0];
            };
            await RenameAsync(model, "", "Factory");
            Require(model.Project.Key == "Factory" && model.Rows.Count == 3 && model.Rows.All(row => row.Server.Project == "Factory") &&
                model.Projects.All(scope => scope.Key != "Plant"), "Project filter follows rename without broadening deployment scope");
            await FlushAsync(model);
        }

        using var restored = new MainWindowModel(new DesktopDialogs(), options);
        await restored.WorkspaceReady;
        Require(restored.TreeMode && restored.Project.Key == "Factory" && restored.Rows.Count == 3 &&
            restored.Current is { Name: "Selected", GroupPath: "Cameras" } target && target.PackageIds.SequenceEqual([monitor.Id, worker.Id]) &&
            target.ActivePackageId == worker.Id && restored.ActivePackage == "Worker" && restored.PackageRows.All(row => row.Selected),
            "Restart restores renamed project, selected device, both package links and the non-default active package");
        Require(!Find(restored, "Area").Expanded, "Collapsed groups follow the renamed project across restart");
        Find(restored, "Area").ToggleCommand.Execute(null);
        Require(Find(restored, "Area/Spare").Members.Count == 0 && Find(restored, "Area/Reserve").Members.Count == 0 &&
            Find(restored, "Cameras").Members.Count == 2,
            "Restart retains named siblings and the empty subgroup");
        restored.Project = restored.Projects.Single(scope => scope.Key == "Other");
        Require(restored.Rows.Single().Server is { Name: "Outside", GroupPath: "" }, "Other projects keep their original ungrouped devices");
        await FlushAsync(restored);
        // 模拟另一个实例先完成写入，验证过期操作不能部分修改内存或覆盖文件。
        await File.AppendAllTextAsync(Config.FileName, Environment.NewLine);
        await RejectAsync(restored, "", "Stale");
        Require(restored.Project.Key == "Other" && restored.Current?.Project == "Other", "Stale workspace write leaves tree scope unchanged");
        await FlushAsync(restored);
    }
}
