namespace Snet.Deploy;

/// <summary>单个普通文件的预览结果，不包含文件正文。</summary>
/// <param name="Path">相对版本根目录、区分大小写的路径。</param>
/// <param name="Kind">当前版本与发布包之间的差异。</param>
/// <param name="Bytes">本次取用的文件大小，单位为字节。</param>
internal sealed record DeploymentDiffFile(string Path, DeploymentDiffKind Kind, long Bytes)
{
    /// <summary>仅需复用远端内容时记录已核实的 SHA-256，包外文件留空。</summary>
    internal string? ReuseHash { get; init; }

    /// <summary>按当前界面语言展示，旧依赖明确标注为保留。</summary>
    public string Status => Kind switch
    {
        DeploymentDiffKind.Unchanged => App.Translate("DeltaUnchanged"),
        DeploymentDiffKind.Added => App.Translate("DeltaAdded"),
        DeploymentDiffKind.Changed => App.Translate("DeltaChanged"),
        DeploymentDiffKind.Preserved => App.Translate("DeltaPreserved"),
        _ => App.Translate("DeltaObsolete")
    };
}
