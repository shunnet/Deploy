namespace Snet.Deploy;

/// <summary>分批审核导入项，不执行上传或项目构建，关闭窗口时取消检查。</summary>
/// <param name="workspace">已经重建导入标识的清单。</param>
/// <param name="local">本机工作区快照。</param>
internal sealed class ImportViewModel(PortableWorkspace workspace, PortableWorkspace local) : BindNotify, IDisposable
{
    readonly UiCancellation session = new();

    /// <summary>兼容没有独立包清单的旧服务器列表和离线预览。</summary>
    /// <param name="records">旧版独立服务器列表。</param>
    /// <param name="known">已知的服务器列表。</param>
    public ImportViewModel(List<Target> records, List<Target> known)
        : this(LegacyWorkspace(records), LegacyWorkspace(known)) { }

    /// <summary>在副本中为旧记录生成一对一的部署包，不修改调用方的记录。</summary>
    /// <param name="servers">旧版独立服务器清单。</param>
    /// <returns>对应的多包工作区。</returns>
    static PortableWorkspace LegacyWorkspace(List<Target> servers)
    {
        var copy = servers.Select(record => record with { PackageIds = [] }).ToList();
        var profiles = new List<PackageProfile>();
        PackageCatalog.Migrate(copy, profiles);
        return new(profiles, copy);
    }

    /// <summary>一次显示全部候选项，后续只通知完成检测的行。</summary>
    public IReadOnlyList<ImportRowViewModel> Rows { get; private set; } = [];

    /// <summary>全部检查完成且存在合法记录才可提交。</summary>
    public bool Completed
    {
        get => GetProperty(() => Completed);
        private set => SetProperty(() => Completed, value);
    }

    /// <summary>先顺序登记冲突，再限制并发检查远端，返回 UI 线程更新已完成的行。</summary>
    /// <returns>所有审核完成或窗口关闭时结束的任务。</returns>
    public async Task CheckAsync()
    {
        var token = session.Token;
        try
        {
            var plan = await Task.Run(() => new ImportPlan(workspace, local.Servers, local.Packages, token), token);
            token.ThrowIfCancellationRequested();
            string waiting = Translate("正在自检…", "Checking…");
            Rows = plan.Rows.Select(row => new ImportRowViewModel(row.Server, row.Error == "" ? waiting : row.Error,
                false, false, row.PackageId)).ToArray();
            OnPropertyChanged(nameof(Rows));
            int cursor = -1;

            // 有界工作队列，单台机器超时不会阻塞其他行；所有 UI 属性更新都回到原同步上下文。
            async Task WorkerAsync()
            {
                while (true)
                {
                    token.ThrowIfCancellationRequested();
                    int index = Interlocked.Increment(ref cursor);
                    if (index >= plan.Rows.Count)
                        return;
                    if (plan.Rows[index].Error != "")
                        continue;
                    var result = await Task.Run(() => plan.CheckAsync(index, token), token);
                    token.ThrowIfCancellationRequested();
                    Rows[index].Complete(result.Report, result.SelectByDefault, result.MissingSource);
                }
            }
            await Task.WhenAll(Enumerable.Range(0, Math.Min(4, Rows.Count)).Select(_ => WorkerAsync()));
            Completed = Rows.Any(row => row.Allowed);
        }
        catch (Exception) when (token.IsCancellationRequested) { }
        catch (Exception error)
        {
            Rows = [new ImportRowViewModel(new Target { Name = Translate("导入自检失败", "Import check failed") }, error.Message, false, false)];
            OnPropertyChanged(nameof(Rows));
        }
    }

    /// <summary>只保留显式勾选的服务器、独立包及已勾选服务器需要的包。</summary>
    /// <returns>可追加到本机的工作区增量。</returns>
    public PortableWorkspace Selection()
    {
        var ids = new HashSet<Guid>();
        var servers = new List<Target>();
        foreach (var row in Rows.Where(row => row.Selected && row.Allowed))
        {
            if (row.PackageId.HasValue)
                ids.Add(row.PackageId.Value);
            else
            {
                servers.Add(row.Server);
                ids.UnionWith(row.Server.PackageIds);
            }
        }
        return new(workspace.Packages.Where(package => ids.Contains(package.Id)).ToList(), servers);
    }

    /// <summary>取消当前连接并停止后续自检。</summary>
    public void Dispose()
    {
        UiCancellation.Request(session);
        _ = session.DisposeAsync();
    }
}
