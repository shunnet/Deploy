namespace Snet.Deploy;

/// <summary>单个队列项的传输结果，区分实际写入、同名跳过和仅创建目录的情况。</summary>
/// <param name="Completed">本次实际提交的文件数，包含零字节文件，不包含目录。</param>
/// <param name="Skipped">按用户选择保留原件、未写入的文件数。</param>
/// <param name="Summary">包含目标名称和统计信息的本地化日志摘要。</param>
internal sealed record TransferResult(int Completed, int Skipped, string Summary);
