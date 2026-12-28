namespace Snet.Deploy;

/// <summary>普通文件的元数据快照，用于检测传输期间的变化。</summary>
/// <param name="Length">文件字节数。</param>
/// <param name="Modified">UTC 最后修改时间。</param>
/// <param name="Mode">远端普通读写执行权限，不含特殊权限位，本机文件为零。</param>
internal sealed record TransferStamp(long Length, DateTime Modified, short Mode = 0);
