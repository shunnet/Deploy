namespace Snet.Deploy;

/// <summary>发布单历史与差异预览的只读快照；列表选择不会直接发起部署。</summary>
internal sealed class ReleaseBoardModel : BindNotify
{
    readonly HashSet<Guid> allowed = [];
    readonly DeploymentDiff? comparison;
    DeploymentDiffFile[]? changes;

    /// <summary>装载最近发布单，禁止恢复已被后来发布替代的任务。</summary>
    /// <param name="runs">按创建时间倒序的发布记录。</param>
    /// <param name="retry">仅显示未完成记录。</param>
    /// <param name="readOnly">演示、只读或已有预约时禁用继续操作。</param>
    internal ReleaseBoardModel(ReleaseRun[] runs, bool retry, bool readOnly)
    {
        if (!readOnly) allowed = Resumable(runs);
        Runs = retry ? runs.Where(r => r.Remaining != 0).ToArray() : runs;
        Selected = Runs.FirstOrDefault(item => allowed.Contains(item.Id)) ?? Runs.FirstOrDefault();
        Title = App.Translate("ReleaseHistory");
    }

    /// <summary>展示一个服务的包差异，只读、不改变部署任务。</summary>
    /// <param name="service">便于核对的目标服务。</param>
    /// <param name="diff">后台完成的差异快照。</param>
    internal ReleaseBoardModel(string service, DeploymentDiff diff)
    {
        comparison = diff;
        Title = App.Translate("ReleasePreview") + " · " + service;
    }

    /// <summary>过滤更新的同主机同包记录，防止用户继续过期部署。</summary>
    /// <param name="runs">由新到旧的历史列表。</param>
    /// <returns>仍可以进入核对步骤的发布单编号。</returns>
    internal static HashSet<Guid> Resumable(IEnumerable<ReleaseRun> runs)
    {
        HashSet<(string Server, Guid Package)> seen = [];
        HashSet<Guid> allowed = [];
        foreach (var run in runs)
        {
            if (!run.HasHistoryGap && run.Remaining != 0 && !run.Tasks.Any(t => t.Stage != ReleaseStep.Completed && seen.Contains((t.Server, t.PackageId))))
                allowed.Add(run.Id);
            foreach (var t in run.Tasks)
                seen.Add((t.Server, t.PackageId));
        }
        return allowed;
    }

    /// <summary>当前视图的标题。</summary>
    public string Title { get; }

    /// <summary>是否显示发布单选择器。</summary>
    public bool History => comparison == null;

    /// <summary>清单模式才提供隐藏相同文件的选项。</summary>
    public bool HasComparison => comparison != null;

    /// <summary>所有可浏览的原始记录。</summary>
    public ReleaseRun[] Runs { get; } = [];

    /// <summary>当前记录，仅在明确继续并再次确认时使用。</summary>
    public ReleaseRun? Selected
    {
        get => field;
        set
        {
            field = value;
            OnPropertyChanged(nameof(Items));
            OnPropertyChanged(nameof(CanResume));
            OnPropertyChanged(nameof(Caption));
            OnPropertyChanged(nameof(Summary));
        }
    }

    /// <summary>详情区按类型选择模板，重用虚拟化列表。</summary>
    public System.Collections.IEnumerable Items => comparison == null ? Selected?.Tasks ?? [] :
        OnlyChanges ? changes ??= comparison.Files.Where(f => f.Kind != DeploymentDiffKind.Unchanged).ToArray() : comparison.Files;

    /// <summary>文件对比支持临时隐藏无需传输的相同文件，保留配置及旧依赖提示。</summary>
    public bool OnlyChanges
    {
        get => field;
        set
        {
            field = value;
            OnPropertyChanged(nameof(Items));
        }
    }

    /// <summary>区分文件对比与原始发布单的上传方式。</summary>
    public string Caption => comparison != null ? App.Translate("ReleaseFilePath") :
        Selected == null ? App.Translate("部署包") : App.Translate("部署包") + " · " + RolloutEditorViewModel.ModeText(Selected.Mode);

    /// <summary>仅允许恢复未完成且未被覆盖的任务。</summary>
    public bool CanResume => Selected != null && allowed.Contains(Selected.Id);

    /// <summary>文件对比结论或任务重试说明。</summary>
    public string Summary => comparison?.Summary ?? (Selected == null ? App.Translate("NoReleaseTasks") :
        Selected.HasHistoryGap ? App.Translate("ReleaseHistoryGap") :
        CanResume ? App.Format("ResumeRemainingFormat", Selected.Remaining) : App.Translate("HistoryReadOnly"));
}
