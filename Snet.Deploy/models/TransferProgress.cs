namespace Snet.Deploy;

/// <summary>整个队列条目累计的传输进度，校验回读不重复计数。</summary>
/// <param name="Completed">已写入的字节数。</param>
/// <param name="Total">排除已跳过文件后的总字节数，允许为零。</param>
/// <param name="Name">当前正在处理的文件或文件夹名称。</param>
internal sealed record TransferProgress(long Completed, long Total, string Name);
