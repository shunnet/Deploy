namespace Snet.Deploy;

/// <summary>单次文件或文件夹传输的交互约定，由调用方调度界面回调。</summary>
/// <param name="Verify">写完后是否回读临时文件并核对 SHA256。</param>
/// <param name="WaitWhilePaused">暂停时等待继续，取消时结束等待。</param>
/// <param name="Progress">接收已节流的字节进度。</param>
/// <param name="ResolveConflict">收到已存在的目标文件完整路径后决定如何处理。</param>
internal sealed record TransferOptions(
    bool Verify,
    Func<CancellationToken, Task> WaitWhilePaused,
    IProgress<TransferProgress> Progress,
    Func<string, CancellationToken, Task<ConflictChoice>> ResolveConflict);
