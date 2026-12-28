namespace Snet.Deploy;

/// <summary>单个普通文件的预检结果与提交记录，保存用户确认的冲突处理选择。</summary>
/// <param name="Path">最终文件路径，包含保留两份时确认的编号。</param>
/// <param name="Stamp">首次规划时的来源文件元数据。</param>
/// <param name="Previous">已授权覆盖的原件元数据，未授权覆盖时为空。</param>
/// <param name="Skipped">原批次是否明确跳过此项。</param>
internal sealed record TransferFileState(string Path, TransferStamp Stamp, TransferStamp? Previous, bool Skipped = false)
{
    /// <summary>写入前持久化的随机分片标识，进程异常退出后仍能精确定位。</summary>
    public Guid? ReservedId { get; set; }

    /// <summary>仅独占创建成功后记录，避免继续或清理未经本任务创建的文件。</summary>
    public Guid? TemporaryId { get; set; }

    /// <summary>成功改名后的文件状态，恢复整个文件夹时据此跳过已提交的文件。</summary>
    public TransferStamp? Committed { get; set; }
}
