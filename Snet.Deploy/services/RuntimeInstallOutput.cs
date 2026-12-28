using System.Text;

namespace Snet.Deploy;

/// <summary>增量读取 SSH.NET 安装命令的两个输出流。每个流单独拼行，保留有界的失败诊断。</summary>
internal sealed class RuntimeInstallOutput
{
    const int MaxLine = 2048;
    const int MaxDiagnostic = 4096;
    readonly byte[] line = new byte[MaxLine];
    readonly StringBuilder tail = new();
    int length;

    /// <summary>仅在安装时使用 SSH.NET PipeStream 的可读字节数，避免阻塞等待换行。命令结束后排空尾部。</summary>
    /// <param name="execution">负责超时、取消和 SSH 生命周期的命令任务。</param>
    /// <param name="output">命令标准输出管道。</param>
    /// <param name="error">命令标准错误管道。</param>
    /// <param name="report">只接收识别后的安装阶段，不能转发未经处理的远端文本。</param>
    /// <param name="token">取消后停止向界面推送进度，仍等待 SSH 命令退出。</param>
    /// <returns>两路最后的诊断信息，供非零退出时定位失败原因。</returns>
    internal static async Task<(string Output, string Error)> FollowAsync(Task execution, Stream output,
        Stream error, Action<string> report, CancellationToken token)
    {
        var stdout = new RuntimeInstallOutput();
        var stderr = new RuntimeInstallOutput();
        byte[] buffer = new byte[4096];
        string last = "";
        void Publish(string stage)
        {
            if (token.IsCancellationRequested || stage.Length == 0 || stage == last)
                return;
            last = stage;
            report(stage);
        }

        while (!execution.IsCompleted)
        {
            await Task.WhenAny(execution, Task.Delay(250)).ConfigureAwait(false);
            if (!execution.IsCompleted)
            {
                stdout.Drain(output, buffer, Publish);
                stderr.Drain(error, buffer, Publish);
            }
        }
        await execution.ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        stdout.Drain(output, buffer, Publish);
        stderr.Drain(error, buffer, Publish);
        stdout.EndLine(Publish);
        stderr.EndLine(Publish);
        return (stdout.tail.ToString().Trim(), stderr.tail.ToString().Trim());
    }

    /// <summary>每轮只读开始时已到达的字节，避免一条流持续输出时另一条流一直得不到处理。</summary>
    /// <param name="pipe">Length 表示当前可读字节数的 SSH.NET 管道。</param>
    /// <param name="buffer">本次命令复用的读缓冲区。</param>
    /// <param name="publish">去重后的阶段通知。</param>
    void Drain(Stream pipe, byte[] buffer, Action<string> publish)
    {
        long available = pipe.Length;
        while (available > 0)
        {
            int count = pipe.Read(buffer, 0, (int)Math.Min(available, buffer.Length));
            if (count == 0)
                break;
            available -= count;
            for (int i = 0; i < count; i++)
            {
                byte value = buffer[i];
                if (value is (byte)'\r' or (byte)'\n')
                    EndLine(publish);
                else if (length < line.Length)
                    line[length++] = value;
            }
        }
    }

    /// <summary>完整行才解码 UTF-8，避免中文跨读取块时乱码。内部阶段标识不写进错误信息。</summary>
    /// <param name="publish">接收本地化的阶段信息。</param>
    void EndLine(Action<string> publish)
    {
        if (length == 0)
            return;
        string text = Encoding.UTF8.GetString(line, 0, length).Trim();
        length = 0;
        if (text.Length == 0)
            return;
        publish(Describe(text));
        if (text.StartsWith("SNET_INSTALL:", StringComparison.Ordinal))
            return;
        tail.AppendLine(text);
        if (tail.Length > MaxDiagnostic)
            tail.Remove(0, tail.Length - MaxDiagnostic);
    }

    /// <summary>识别安装脚本、官方 SDK 安装器与 APT 的真实阶段。未知输出不作为进度，避免泄露源地址和参数。</summary>
    /// <param name="line">单行标准输出或标准错误。</param>
    /// <returns>选用当前界面语言的状态文案，未识别时返回空字符串。</returns>
    internal static string Describe(string line)
    {
        if (line.StartsWith("dotnet-install:", StringComparison.Ordinal))
            line = line["dotnet-install:".Length..].TrimStart();
        return line switch
        {
            "SNET_INSTALL:apt-update" => Translate("正在更新 APT 软件包索引", "Updating the APT package index"),
            "SNET_INSTALL:apt-install" => Translate("正在安装系统依赖", "Installing system dependencies"),
            "SNET_INSTALL:script" => Translate("正在下载 .NET 官方安装脚本", "Downloading the .NET install script"),
            "SNET_INSTALL:sdk" => Translate("正在获取 .NET SDK 版本信息", "Resolving the .NET SDK version"),
            "SNET_INSTALL:done" => Translate("安装命令已执行，等待退出状态", "Waiting for the installer exit status"),
            _ when line.StartsWith("Attempting to download", StringComparison.Ordinal) =>
                Translate("正在下载 .NET SDK", "Downloading the .NET SDK"),
            _ when line.StartsWith("Download attempt", StringComparison.Ordinal) =>
                Translate(".NET SDK 下载未成功，安装器正在重试", "The installer is retrying the .NET SDK download"),
            _ when line.StartsWith("Extracting archive", StringComparison.Ordinal) =>
                Translate("正在解压 .NET SDK", "Extracting the .NET SDK"),
            _ when line.StartsWith("Downloaded file size is ", StringComparison.Ordinal) &&
                long.TryParse(line["Downloaded file size is ".Length..].Split(' ')[0], out var bytes) && bytes > 0 =>
                Translate($"已下载 {bytes / 1048576d:F1} MiB，正在核对文件大小", $"Downloaded {bytes / 1048576d:F1} MiB. Checking file size"),
            _ when line.StartsWith("Installed version is ", StringComparison.Ordinal) =>
                Translate("正在检查 SDK 安装结果", "Checking the installed SDK"),
            _ when line.StartsWith("Get:", StringComparison.Ordinal) => Translate("正在下载系统依赖", "Downloading system dependencies"),
            _ when line.StartsWith("Unpacking ", StringComparison.Ordinal) => Translate("正在解包系统依赖", "Unpacking system dependencies"),
            _ when line.StartsWith("Setting up ", StringComparison.Ordinal) => Translate("正在配置系统依赖", "Configuring system dependencies"),
            _ => ""
        };
    }
}
