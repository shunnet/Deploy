namespace Snet.Deploy;

/// <summary>仅包含已本地化的简短摘要，不向系统通知写入路径、控制台输出或错误详情。</summary>
/// <param name="Kind">事件类别。</param>
/// <param name="Message">单机或短时间内的同类合并摘要。</param>
internal sealed record TrayNotice(TrayNoticeKind Kind, string Message);
