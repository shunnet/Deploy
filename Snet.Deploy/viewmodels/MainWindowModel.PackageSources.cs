namespace Snet.Deploy;

/// <summary>后台检查本地发布来源，独立于主机选择、SSH 状态与部署任务。</summary>
internal sealed partial class MainWindowModel
{
    UiCancellation? sourceWatch;
    IAsyncRelayCommand<PackageChoice>? relocatePackageCommand;

    /// <summary>从警告图标直接选择替代文件，不通过属性编辑器重新生成服务参数。</summary>
    public IAsyncRelayCommand<PackageChoice> RelocatePackageCommand => relocatePackageCommand ??=
        new AsyncRelayCommand<PackageChoice>(row => RunGuardedAsync(() => RelocatePackageAsync(row)));

    /// <summary>校验用户选择的文件，仅在目录快照仍有效时提交新路径。</summary>
    /// <param name="row">待修复的共享包行。</param>
    /// <returns>选择、验证与保存任务。</returns>
    async Task RelocatePackageAsync(PackageChoice? row)
    {
        if (row == null || !SelectPackageRow(row) || !row.HasSourceProblem || !Writable() || saving)
            return;
        var path = dialogs.ChoosePackageSource(row.Package.Name);
        if (path == null || closing)
            return;
        var token = lifetime.Token;
        PackageProfile updated;
        try
        {
            updated = await Task.Run(() => new PackageSourceProbe(row.Package).Relocate(path, token), token);
        }
        catch (InvalidDataException error)
        {
            Log(row.Package.Name + " · " + path + " · " + error.Message + " · " +
                Translate("已保留原配置", "Original settings kept"), "Error");
            return;
        }
        if (closing || !PackageRows.Contains(row))
            return;
        var next = packages.ToList();
        int index = next.FindIndex(package => ReferenceEquals(package, row.Package));
        if (index < 0)
            return;
        next[index] = updated;
        await CommitPackagesAsync(next);
        Log(Translate("已更新部署包路径", "Package source updated") + " · " + updated.Name + " · " + path);
    }

    /// <summary>启动、导入、修改目录或部署发现来源失效时立即复核。离线演示不探测真实磁盘。</summary>
    void RefreshPackageSources()
    {
        UiCancellation.Request(sourceWatch);
        if (closing || preview || PackageRows.Count == 0)
            return;
        sourceWatch = new UiCancellation(lifetime.Token);
        _ = WatchPackageSourcesAsync(PackageRows, sourceWatch);
    }

    /// <summary>每五秒在后台比较文件状态，串行检查避免重复打开大 ZIP。仅将变化项回传给原目录。</summary>
    /// <param name="rows">本轮目录的行快照。</param>
    /// <param name="watch">目录或语言更改时取消旧任务。</param>
    /// <returns>工作台关闭或快照失效时结束的监视任务。</returns>
    async Task WatchPackageSourcesAsync(IReadOnlyList<PackageChoice> rows, UiCancellation watch)
    {
        var token = watch.Token;
        try
        {
            var probes = rows.Select(row => new PackageSourceProbe(row.Package)).ToArray();
            while (!token.IsCancellationRequested)
            {
                var changes = await Task.Run(() =>
                {
                    List<(int Index, string Problem, string Version)> results = [];
                    for (int i = 0; i < probes.Length; i++)
                        if (probes[i].Inspect(token) is { } result)
                            results.Add((i, result.Problem, result.Version));
                    return results;
                }, token);
                if (closing || watch != sourceWatch || rows != PackageRows || token.IsCancellationRequested)
                    return;
                foreach (var change in changes)
                {
                    var row = rows[change.Index];
                    row.SourceProblem = change.Problem;
                    row.Version = change.Version;
                }
                await Task.Delay(TimeSpan.FromSeconds(5), token);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        finally
        {
            if (watch == sourceWatch)
                sourceWatch = null;
            await watch.DisposeAsync();
        }
    }
}
