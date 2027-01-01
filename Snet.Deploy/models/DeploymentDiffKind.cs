namespace Snet.Deploy;

/// <summary>发布包与运行版本之间的文件差异，包外文件始终保留。</summary>
internal enum DeploymentDiffKind
{
    /// <summary>同一路径下字节数和内容摘要一致。</summary>
    Unchanged,

    /// <summary>当前版本中没有该文件。</summary>
    Added,

    /// <summary>同名文件内容不同，将应用本地版本。</summary>
    Changed,

    /// <summary>按现场配置策略或包外文件继承规则保留。</summary>
    Preserved,

    /// <summary>疑似不再随包发布的旧依赖，只提示，不删除。</summary>
    Obsolete
}
