namespace Snet.Deploy;

/// <summary>单次文件或文件夹传输的交互约定，由调用方调度界面回调。</summary>
/// <param name="Verify">写完后是否回读临时文件并核对 SHA256。</param>
/// <param name="WaitWhilePaused">分块边界检查暂停或取消。持久化队列通过暂停异常通知上层保存断点。</param>
/// <param name="Progress">接收已节流的字节进度。</param>
/// <param name="ResolveConflict">收到已存在的目标文件完整路径后决定如何处理。</param>
internal sealed record TransferOptions(
    bool Verify,
    Func<CancellationToken, Task> WaitWhilePaused,
    IProgress<TransferProgress> Progress,
    Func<string, CancellationToken, Task<ConflictChoice>> ResolveConflict)
{
    /// <summary>本次传输独占的断点记录。未提供时保持原有的一次性传输行为。</summary>
    public TransferCheckpoint? Checkpoint { get; init; }

    /// <summary>复制前原子写入预检计划，进程崩溃不依赖退出回调。</summary>
    public TransferJournal? Journal { get; init; }

    /// <summary>区分正在保存断点时的关窗中止和显式取消。</summary>
    public Func<bool>? PauseRequested { get; init; }

    /// <summary>立即中断只读的长时间前缀校验，不打断对分片的写入。</summary>
    public CancellationToken PauseToken { get; init; }
}
