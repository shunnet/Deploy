namespace Snet.Deploy;

/// <summary>工作台与批量运维共用的日志格式和可见文本上限。</summary>
internal static class ActivityLog
{
    /// <summary>滚动日志最多保留的字符数，单项原始结果由运维引擎单独限长。</summary>
    internal const int MaximumLength = 24000;

    /// <summary>使用事件发生时的本地时间生成 Snet 高亮标记和日志正文。</summary>
    /// <param name="category">日志级别或执行阶段。</param>
    /// <param name="at">产生该消息的时间。</param>
    /// <param name="message">可展示的消息内容。</param>
    /// <returns>与主页日志同格式的单条消息。</returns>
    internal static string Format(string category, DateTimeOffset at, string message) =>
        $"[ {category} ] {at:HH:mm:ss} : {message[..Math.Min(message.Length, MaximumLength - 50)]}";
}
