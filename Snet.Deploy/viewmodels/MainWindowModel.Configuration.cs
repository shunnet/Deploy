namespace Snet.Deploy;

/// <summary>负责配置交换、审核与本地原子保存。</summary>
internal sealed partial class MainWindowModel
{
    bool saving;

    /// <summary>提交期间不能对即将替换的服务器启动新任务。</summary>
    internal bool Saving => saving;

    /// <summary>保持 UI 写入互斥，完成持久化后才允许发布新状态。</summary>
    /// <param name="next">服务器列表快照。</param>
    /// <param name="catalog">部署包清单快照。</param>
    /// <param name="validate">是否在保存前重新检查绑定和冲突。</param>
    /// <param name="directory">显式分组目录，缺省保留现有目录。</param>
    /// <returns>校验和持久化任务。</returns>
    async Task SaveAsync(List<Target> next, List<PackageProfile> catalog, bool validate = false, ServerGroupPath[]? directory = null)
    {
        if (saving)
            throw new InvalidOperationException(Translate("正在保存配置，请稍后重试。", "Configuration is being saved. Please retry."));
        saving = true;
        try
        {
            foreach (var row in rows)
                row.Update();
            if (validate)
                await Task.Run(() => PackageCatalog.Materialize(next, catalog), lifetime.Token);
            await Config.SaveGroupedAsync(next, catalog, directory ?? groupDirectory, lifetime.Token);
        }
        finally
        {
            saving = false;
            foreach (var row in rows)
                row.Update();
            // 等待调用方先提交新快照，防止向即将被替换的旧记录发起预检。
            if (pendingPreflight != null)
                _ = Application.Current.Dispatcher.InvokeAsync(ResumePreflight, System.Windows.Threading.DispatcherPriority.Background);
        }
    }

    /// <summary>编辑副本，写入配置成功后才替换原始记录。</summary>
    /// <param name="original">原始服务器，新增时为空。</param>
    /// <param name="copy">是否复制为另一台服务器。</param>
    /// <param name="location">从树节点新增时预填的项目和分组。</param>
    void EditServer(Target? original, bool copy = false, ServerGroupPath? location = null)
    {
        if (readOnly || saving || batch != null || original != null && IsBusy(original))
            return;
        var editor = new ServerEditorViewModel(original, copy, packages, async target =>
        {
            if (!Writable())
                throw new InvalidOperationException(Translate("演示模式不保存", "Preview is read-only"));
            var next = items.ToList();
            bool inheritedConnection = false;
            if (copy || original == null)
                next.Add(target);
            else
            {
                int index = next.FindIndex(x => ReferenceEquals(x, original));
                if (index < 0 || IsBusy(original))
                    throw new InvalidOperationException(Translate("服务器已变更或正在执行任务，请稍后重试。", "Server changed or busy. Please retry."));
                if (original.SameHost(target) && original.User == target.User)
                {
                    inheritedConnection = original.SshVerified && original.Key == target.Key &&
                        original.Secret == target.Secret && original.Pin == target.Pin;
                    target = PreserveSession(original, target);
                }
                next[index] = target;
            }
            await SaveAsync(next, packages, validate: true);
            if (inheritedConnection && original is { State: "离线" })
                ClearConnection(target);
            if (!copy && original != null && original.Key == target.Key && original.Secret == target.Secret &&
                original.SudoPassword == target.SudoPassword && original.Pin == target.Pin)
                RebindFiles(original, target);
            items.Clear();
            items.AddRange(next);
            Current = target;
            if (project != "")
                project = target.Project;
            if (location != null)
                RevealGroupServer(target);
            SetProperty(() => Query, "");
            page = Filter().TakeWhile(x => !ReferenceEquals(x, target)).Count() / 20;
            Refresh();
        }, () => EditPackage(null), enableConnectionTest: !preview,
            locations: items.Select(server => new ServerGroupPath(server.Project, server.GroupPath)).Concat(groupDirectory));
        if (location != null)
            PrefillServerGroup(editor.Connection, location);
        dialogs.Edit(editor);
    }

    /// <summary>同一主机和账户沿用发布结果及当前服务。更改 SSH 凭据后不能继承已验证状态。</summary>
    /// <param name="original">编辑前的记录。</param>
    /// <param name="target">已校验的新配置。</param>
    /// <returns>只继承仍然有效的会话信息。</returns>
    Target PreserveSession(Target original, Target target)
    {
        target.SessionId = original.SessionId;
        target.LastDeployment = original.LastDeployment;
        target.LastDeploymentError = original.LastDeploymentError;
        target.Stage = original.Stage;
        target.Interrupted = original.Interrupted;
        if (original.Key == target.Key && original.Secret == target.Secret && original.Pin == target.Pin)
        {
            target.SshVerified |= original.SshVerified;
            target.Snapshot = original.Snapshot;
            target.History = original.History;
            target.Arch = original.Arch;
            if (target.SshVerified)
                target.State = "已连接";
            else if (original.State == "离线")
                target.State = "离线";
        }
        if (target.PackageIds.Contains(original.ActivePackageId))
            return packages.First(package => package.Id == original.ActivePackageId).Bind(target);
        return target;
    }

    /// <summary>导出菜单状态，与浮层关闭事件双向同步。</summary>
    public bool ExportMenuOpen
    {
        get => GetProperty(() => ExportMenuOpen);
        set => SetProperty(() => ExportMenuOpen, value);
    }

    /// <summary>完整备份与跨设备交换使用独立入口，避免凭据进入普通清单。</summary>
    /// <param name="format">空值打开菜单，backup 导出加密备份，manifest 导出清单。</param>
    /// <returns>操作完成或用户取消的任务。</returns>
    Task ExportAsync(string? format) => RunGuardedAsync(async () =>
    {
        if (format == null)
        {
            ExportMenuOpen = true;
            return;
        }
        ExportMenuOpen = false;
        if (loading || saving || importCommand?.IsRunning == true)
        {
            Log(Translate("配置正在读写，完成后再导出。", "Wait for configuration changes to finish before exporting."), "Warn");
            return;
        }
        if (format == "manifest")
            await ExportManifestAsync();
        else if (format == "backup" && Writable())
            await ExportBackupAsync();
    });

    /// <summary>导出可分享的清单，写入环境变量与参数之前明确提示明文内容。</summary>
    /// <returns>导出任务。</returns>
    async Task ExportManifestAsync()
    {
        if (packages.Count == 0)
        {
            Log(Translate("没有可导出的部署包", "No packages to export"));
            return;
        }
        var file = dialogs.ChooseConfiguration(true);
        if (file == null)
            return;
        if (!Path.GetExtension(file).Equals(".json", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException(Translate("清单文件请使用 .json 扩展名。", "Use .json for a manifest."));
        var data = new PortableWorkspace([.. packages], items.Select(item => item with { PackageIds = [.. item.PackageIds], Tags = [.. item.Tags] }).ToList())
        {
            Groups = groupDirectory
        };
        if (Config.HasStartupValues(data) && !await dialogs.ConfirmAsync(Translate("确认导出部署配置", "Confirm configuration export"),
            Translate("环境变量和启动参数将以明文写入 JSON。请确认其中没有密钥、口令或令牌。SSH 和 sudo 凭据不会导出。是否继续？",
                "Environment variables and startup arguments are exported as plain text. Check that they contain no keys, passwords or tokens. SSH and sudo credentials are excluded. Continue?")))
            return;
        await Config.WriteExportAsync(file, data, lifetime.Token);
        Log(Translate("已导出服务器列表", "Servers exported"));
    }

    /// <summary>等界面操作的最后一份快照落盘，避免刚切换视图就备份到旧值。</summary>
    /// <returns>配置写入阶段已经结束的任务。</returns>
    async Task FlushConfigurationAsync()
    {
        if (!await FlushPreferencesAsync() || !await savingServerView ||
            quickCommands != null && !await quickCommands.FlushAsync())
            throw new IOException(Translate("有设置未能保存，请检查 config 目录权限后重试。",
                "Some settings could not be saved. Check access to the config directory and retry."));
        if (saving || browsers.Any(pair => pair.Value.SavingFiles))
            throw new InvalidOperationException(Translate("配置仍在写入，请稍后重试。", "Settings are still being saved. Please retry."));
    }

    /// <summary>按明确的文件白名单导出当前账户加密的完整配置，无需预先添加部署包。</summary>
    /// <returns>加密文件写入完成的任务。</returns>
    async Task ExportBackupAsync()
    {
        var file = dialogs.ChooseConfiguration(true, true);
        if (file == null)
            return;
        if (!Path.GetExtension(file).Equals(".snetbackup", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException(Translate("完整备份请使用 .snetbackup 扩展名。", "Use .snetbackup for a full backup."));
        await FlushConfigurationAsync();
        await WorkspaceBackup.ExportAsync(Config.Root, file, lifetime.Token);
        Log(Translate("已导出完整配置，仅本机当前 Windows 账户可恢复。", "Full backup exported. Restore with this Windows account on this PC.") + " · " + file);
    }

    /// <summary>先读取并校验密文，确认后只恢复审核过的快照。恢复不发起任何远程操作。</summary>
    /// <param name="file">用户选择的本机备份文件。</param>
    /// <returns>用户取消或工作台完成恢复的任务。</returns>
    async Task RestoreBackupAsync(string file)
    {
        var plan = await WorkspaceBackup.ReadAsync(file, lifetime.Token);
        string settings = string.Join(" · ", plan.FileNames.Where(name => !name.Contains('/')));
        string details = Translate(
            $"将恢复 {plan.Count} 个配置文件，含 {plan.ServerCount} 台服务器、{plan.PackageCount} 个部署包、{plan.DirectoryCount} 份目录偏好。",
            $"Restore {plan.Count} settings files with {plan.ServerCount} servers, {plan.PackageCount} packages and {plan.DirectoryCount} folder profiles.");
        if (!await dialogs.ConfirmAsync(Translate("恢复完整配置", "Restore full backup"),
            $"{file}\n\n{details}\n{settings}\n\n" + Translate(
                "仅恢复可信备份。备份可包含登录凭据、主机信任、快捷命令和自动清理策略。将先备份并替换同名配置，未包含的文件保持不变。成功后程序将关闭，是否继续？",
                "Use a trusted backup only. It can contain credentials, trusted hosts, commands and cleanup rules. Matching files will be backed up and replaced. Other files stay unchanged. The app will close on success. Continue?")))
            return;
        await dialogs.RestoreAndCloseAsync(async () =>
        {
            await FlushConfigurationAsync();
            if (active.Count > 0 || batch != null || reservations.Count > 0 || exportCommand?.IsRunning == true ||
                saveLogCommand?.IsRunning == true || browsers.Any(pair => pair.Value.Running))
                throw new InvalidOperationException(Translate("请等待当前任务完成后再恢复配置。", "Wait for active tasks to finish before restoring settings."));
            return await WorkspaceBackup.RestoreAsync(Config.Root, plan, lifetime.Token);
        });
    }

    /// <summary>确认来源后按行检查，只提交勾选的服务器和部署包。</summary>
    /// <returns>导入审核及保存任务。</returns>
    Task ImportAsync() => RunGuardedAsync(async () =>
    {
        if (saving || loading || preview || exportCommand?.IsRunning == true)
            return;
        var file = dialogs.ChooseConfiguration(false);
        if (file == null)
            return;
        if (Path.GetExtension(file).Equals(".snetbackup", StringComparison.OrdinalIgnoreCase))
        {
            await RestoreBackupAsync(file);
            return;
        }
        if (!Writable() || !await dialogs.ConfirmAsync(Translate("确认导入来源", "Confirm import source"), file +
            Translate("\n将读取本地文件并连接列表中的 SSH 主机。请确认列表可信。", "\nChecks contact listed SSH hosts. Continue only for a trusted list.")))
            return;
        var token = lifetime.Token;
        var data = await Task.Run(async () =>
        {
            var text = await File.ReadAllTextAsync(file, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            return Config.ParseWorkspace(text);
        }, token);
        token.ThrowIfCancellationRequested();
        using var review = new ImportViewModel(data, new PortableWorkspace([.. packages], items.Select(item => item with { }).ToList()));
        if (!dialogs.Review(review) || !review.Completed)
            return;
        var added = review.Selection();
        if (added.Packages.Count == 0)
            return;

        var combined = packages.Concat(added.Packages).ToList();
        var merged = items.Concat(added.Servers).ToList();
        var importedProjects = added.Servers.Select(server => server.Project).ToHashSet();
        var groups = ServerGroups.ValidateDirectory(groupDirectory.Concat(data.Groups.Where(group => importedProjects.Contains(group.Project))));
        await SaveAsync(merged, combined, validate: true, directory: groups);
        groupDirectory = groups;
        packages = combined;
        if (added.Servers.Count > 0)
        {
            project = "";
            int first = items.Count;
            items.AddRange(added.Servers);
            Current = items[first];
            SetProperty(() => Query, "");
            page = first / 20;
        }
        Refresh();
        Log(Translate($"已导入 {added.Packages.Count} 个部署包、{added.Servers.Count} 台服务器。",
            $"Imported {added.Packages.Count} packages and {added.Servers.Count} servers."));
    });
}
