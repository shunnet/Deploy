namespace Snet.Deploy;

/// <summary>固定一次部署的服务器和程序身份，进度消息不依赖界面当前选中的包。</summary>
/// <param name="server">本次任务所属的服务器名称。</param>
/// <param name="package">正在处理的单个部署包名称。</param>
internal sealed class DeploymentLog(string server, string package)
{
    /// <summary>标明服务器，避免含有加号或斜杠的服务器名称被当成多个程序。</summary>
    /// <param name="name">用户配置的服务器名。</param>
    /// <returns>带字段名的服务器前缀。</returns>
    internal static string Server(string name) => Translate($"服务器「{name}」 - ", $"Server [{name}] - ");

    /// <summary>操作统一处理失败时由上层添加服务器前缀，避免记录两次服务器名。</summary>
    /// <param name="message">当前程序的阶段或错误说明。</param>
    /// <returns>只包含当前程序和消息的文本。</returns>
    internal string ProgramMessage(string message) => Translate($"程序「{package}」 - ", $"App [{package}] - ") + message;

    /// <summary>为当前包的预检、构建、上传和服务输出添加明确归属。</summary>
    /// <param name="message">该程序本次操作的消息。</param>
    /// <returns>当前服务器、正在处理的程序和操作详情。</returns>
    internal string Format(string message) => Server(server) + ProgramMessage(message);

    /// <summary>按远端写入应答计算进度，传输任务正常结束前最多显示 99%。</summary>
    /// <param name="acknowledged">当前 ZIP 已确认的字节数。</param>
    /// <param name="length">当前 ZIP 的总字节数。</param>
    /// <param name="seconds">本包已用的秒数。</param>
    /// <returns>当前包的上传进度和平均速率。</returns>
    internal static string Uploading(long acknowledged, long length, double seconds)
    {
        int percent = (int)Math.Clamp(100d * acknowledged / Math.Max(1, length), 0, 99);
        double speed = acknowledged / 1048576d / Math.Max(.001, seconds);
        return Translate("正在上传", "Uploading") + $" {percent}% · {speed:F1} MiB/s";
    }

    /// <summary>仅在上传任务成功之后生成一次完成记录。</summary>
    /// <param name="length">已传输的 ZIP 字节数。</param>
    /// <param name="seconds">当前包上传使用的秒数。</param>
    /// <returns>完成进度、大小、耗时和平均速率。</returns>
    internal static string Uploaded(long length, double seconds)
    {
        double size = length / 1048576d;
        return Translate("上传完成", "Uploaded") + $" 100% · {size:F1} MiB · {seconds:F1} s · {size / Math.Max(.001, seconds):F1} MiB/s";
    }
}
