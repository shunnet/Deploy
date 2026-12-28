namespace Snet.Deploy;

/// <summary>到达安全暂停点后退出当前传输，保留已写入的分片，区别于主动取消。</summary>
internal sealed class TransferPausedException : OperationCanceledException;
