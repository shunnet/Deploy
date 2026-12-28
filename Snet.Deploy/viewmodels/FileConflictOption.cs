namespace Snet.Deploy;

/// <summary>冲突选项与本地化说明，展示顺序不影响实际操作。</summary>
/// <param name="Choice">提交给传输服务的处理方式。</param>
/// <param name="Title">处理方式名称。</param>
/// <param name="Detail">对当前目标文件的影响。</param>
internal sealed record FileConflictOption(ConflictChoice Choice, string Title, string Detail);
