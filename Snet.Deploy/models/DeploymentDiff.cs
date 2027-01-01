namespace Snet.Deploy;

/// <summary>单包预览快照。上传前重新比对，避免按已过期的预览复用远端文件。</summary>
/// <param name="Files">包括现场文件和疑似旧依赖的逐文件差异。</param>
/// <param name="FullBytes">完整压缩包的字节数。</param>
/// <param name="IncrementalBytes">根据原 ZIP 压缩长度和清单开销估计的增量上传字节数。</param>
internal sealed record DeploymentDiff(IReadOnlyList<DeploymentDiffFile> Files, long FullBytes, long IncrementalBytes)
{
    /// <summary>可以直接复用的同内容文件数。</summary>
    public int Unchanged { get; } = Files.Count(file => file.Kind == DeploymentDiffKind.Unchanged);

    /// <summary>新增文件数。</summary>
    public int Added { get; } = Files.Count(file => file.Kind == DeploymentDiffKind.Added);

    /// <summary>用包内版本覆盖的文件数。</summary>
    public int Changed { get; } = Files.Count(file => file.Kind == DeploymentDiffKind.Changed);

    /// <summary>继承的现场数据与配置文件数，不重复统计旧依赖。</summary>
    public int Preserved { get; } = Files.Count(file => file.Kind == DeploymentDiffKind.Preserved);

    /// <summary>仍保留在新版本中的疑似旧依赖数。</summary>
    public int Obsolete { get; } = Files.Count(file => file.Kind == DeploymentDiffKind.Obsolete);

    /// <summary>相较直接发送完整 ZIP 预计可节约的字节数。</summary>
    public long SavedBytes => Math.Max(0L, FullBytes - IncrementalBytes);

    /// <summary>预览与上传日志共用的本地化统计。</summary>
    public string Summary => App.Format("DeltaSummaryFormat", Unchanged, Added, Changed, Preserved, Obsolete,
        IncrementalBytes, SavedBytes);
}
