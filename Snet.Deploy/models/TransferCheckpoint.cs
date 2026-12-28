namespace Snet.Deploy;

/// <summary>单个上传文件、目录树或下载文件的可恢复任务，不包含服务器凭据。</summary>
internal sealed class TransferCheckpoint
{
    /// <summary>唯一对应一份受保护的本机任务记录。</summary>
    public Guid Id { get; init; } = Guid.NewGuid();

    /// <summary>同一次点击上传时选中的任务共享一个批次标识。</summary>
    public Guid BatchId { get; init; } = Guid.NewGuid();

    /// <summary>在原始批次中的顺序。</summary>
    public int Order { get; init; }

    /// <summary>上传时的本机来源或下载时的 Ubuntu 文件路径。</summary>
    public string Source { get; init; } = "";

    /// <summary>开始传输时锁定的接收目录，继续时不使用当前浏览位置。</summary>
    public string Destination { get; init; } = "";

    /// <summary>是否由 Ubuntu 下载到本机。</summary>
    public bool Download { get; init; }

    /// <summary>来源是否为本机目录树。</summary>
    public bool Folder { get; init; }

    /// <summary>是否需要在最终改名前回读校验。</summary>
    public bool Verify { get; init; }

    /// <summary>上次显示的累计进度。实际续传偏移由接收端的分片长度及内容决定。</summary>
    public TransferProgress? Progress { get; set; }

    /// <summary>是否已完成上次预检，以便拒绝在暂停期间悄然新增或移除的来源。</summary>
    public bool Planned { get; set; }

    /// <summary>已预写计划但尚未正常暂停或结束。重启后要从实际分片重新取得进度。</summary>
    public bool InFlight { get; set; }

    /// <summary>预检时确定的本机目录集合，包含顶层和空目录，恢复时逐项核对。</summary>
    public HashSet<string> Directories { get; init; } = new(StringComparer.Ordinal);

    /// <summary>来源绝对路径对应的冲突选择、临时文件和提交状态。</summary>
    public Dictionary<string, TransferFileState> Files { get; init; } = new(StringComparer.Ordinal);
}
