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
    /// <returns>校验和持久化任务。</returns>
    async Task SaveAsync(List<Target> next, List<PackageProfile> catalog, bool validate = false)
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
            await Config.SaveAsync(next, catalog, lifetime.Token);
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
    void EditServer(Target? original, bool copy = false)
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
            SetProperty(() => Query, "");
            page = Filter().TakeWhile(x => !ReferenceEquals(x, target)).Count() / 20;
            Refresh();
        }, () => EditPackage(null), enableConnectionTest: !preview);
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

    /// <summary>导出独立快照，写入非敏感环境变量与参数之前明确提示明文内容。</summary>
    /// <returns>导出任务。</returns>
    Task ExportAsync() => RunGuardedAsync(async () =>
    {
        if (packages.Count == 0)
        {
            Log(Translate("没有可导出的部署包", "No packages to export"));
            return;
        }
        var file = dialogs.ChooseJson(true);
        if (file == null)
            return;
        var data = new PortableWorkspace([.. packages], items.Select(item => item with { PackageIds = [.. item.PackageIds] }).ToList());
        if (Config.HasStartupValues(data) && !await dialogs.ConfirmAsync(Translate("确认导出部署配置", "Confirm configuration export"),
            Translate("环境变量和启动参数将以明文写入 JSON。请确认其中没有密钥、口令或令牌。SSH 和 sudo 凭据不会导出。是否继续？",
                "Environment variables and startup arguments are exported as plain text. Check that they contain no keys, passwords or tokens. SSH and sudo credentials are excluded. Continue?")))
            return;
        await Config.WriteExportAsync(file, data, lifetime.Token);
        Log(Translate("已导出服务器列表", "Servers exported"));
    });

    /// <summary>确认来源后按行检查，只提交勾选的服务器和部署包。</summary>
    /// <returns>导入审核及保存任务。</returns>
    Task ImportAsync() => RunGuardedAsync(async () =>
    {
        if (saving || !Writable())
            return;
        var file = dialogs.ChooseJson(false);
        if (file == null || !await dialogs.ConfirmAsync(Translate("确认导入来源", "Confirm import source"), file +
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
        await SaveAsync(merged, combined, validate: true);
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
