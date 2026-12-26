namespace Snet.Deploy;

/// <summary>负责配置交换、审核与本地原子保存。</summary>
internal sealed partial class MainWindowModel
{
    /// <summary>编辑副本，写入配置成功后才替换原始记录。</summary>
    void EditServer(Target? original, bool copy = false)
    {
        if (readOnly || batch != null || original != null && active.ContainsKey(original))
            return;
        var editor = new ServerEditorViewModel(original, copy, packages, target =>
        {
            if (!Writable())
                throw new InvalidOperationException(Translate("演示模式不保存", "Preview is read-only"));
            if (items.Any(x => (copy || !ReferenceEquals(original, x)) && x.Overlaps(target)))
                throw new InvalidDataException(Translate("同一主机服务或目录冲突", "Service or directory conflict"));
            var next = items.ToList();
            if (copy || original == null)
                next.Add(target);
            else
                next[next.FindIndex(x => ReferenceEquals(x, original))] = target;
            Commit(next, target);
        }, () => EditPackage(null));
        dialogs.Edit(editor);
    }

    /// <summary>更新配置，并定位到新增或修改后的服务器。</summary>
    void Commit(List<Target> next, Target target)
    {
        PackageCatalog.Materialize(next, packages);
        Config.Save(next, packages);
        items.Clear();
        items.AddRange(next);
        Current = target;
        Query = "";
        if (project != "")
            project = target.Project;
        page = Filter().TakeWhile(x => !ReferenceEquals(x, target)).Count() / 20;
        Refresh();
    }

    /// <summary>导出可移植记录，保留本机信任库。</summary>
    Task ExportAsync() => RunGuardedAsync(async () =>
    {
        if (packages.Count == 0)
        {
            Log(Translate("没有可导出的服务器", "No servers"));
            return;
        }
        var file = dialogs.ChooseJson(true);
        if (file == null)
            return;
        if (file.Equals(Config.FileName, StringComparison.OrdinalIgnoreCase))
            throw new IOException(Translate("不能覆盖本机配置", "Cannot overwrite local settings"));
        await File.WriteAllTextAsync(file, Config.ExportWorkspace(new(packages, items)), lifetime.Token);
        Log(Translate("已导出服务器列表", "Servers exported"));
    });

    /// <summary>先确认输入来源，仅保存用户选中的合法目标。</summary>
    Task ImportAsync() => RunGuardedAsync(async () =>
    {
        if (!Writable())
            return;
        var file = dialogs.ChooseJson(false);
        if (file == null || !await dialogs.ConfirmAsync(Translate("确认导入来源", "Confirm import source"), file +
            Translate("\n将读取本地文件并连接列表中的 SSH 主机。请确认列表可信。", "\nChecks contact listed SSH hosts. Continue only for a trusted list.")))
            return;
        var data = Config.ParseWorkspace(await File.ReadAllTextAsync(file, lifetime.Token));
        var records = data.Servers;
        if (records.Count == 0)
        {
            CommitPackages(packages.Concat(data.Packages).ToList());
            return;
        }
        using var review = new ImportViewModel(records, items, data.Packages, packages);
        if (!dialogs.Review(review))
            return;
        var added = review.Rows.Where(x => x.Allowed && x.Selected).Select(x => x.Server).ToList();
        if (added.Count == 0)
            return;
        project = "";
        var combined = packages.Concat(data.Packages.Where(p => added.Any(t => t.PackageIds.Contains(p.Id)) || !records.Any(t => t.PackageIds.Contains(p.Id)))).ToList();
        var merged = items.Concat(added).ToList();
        PackageCatalog.Materialize(merged, combined);
        Config.Save(merged, combined);
        packages = combined;
        items.AddRange(added);
        Current = added[0];
        Query = "";
        Refresh();
    });
}
