using System.Text;
using Renci.SshNet.Common;
using Snet.Deploy;

/// <summary>使用 SSH.NET 内存管道模拟安装过程，不建立 SSH 连接或执行安装脚本。</summary>
internal static class RuntimeInstallOutputChecks
{
    /// <summary>验证安装进度、诊断边界及命令的异常退出。</summary>
    /// <param name="check">测试宿主的断言和结果报告委托。</param>
    /// <returns>全部离线检查完成的任务。</returns>
    internal static async Task RunAsync(Action<bool, string> check)
    {
        CheckStages(check);
        await CheckLiveOutputAsync(check);
        await CheckDiagnosticsAsync(check);
        await CheckInterruptionAsync(check);
    }

    /// <summary>核对依赖与 SDK 阶段，下载大小以安装器报告的有效字节数为准。</summary>
    /// <param name="check">验证本地化进度及异常输入的断言委托。</param>
    static void CheckStages(Action<bool, string> check)
    {
        string[] stages = ["SNET_INSTALL:apt-update", "SNET_INSTALL:apt-install", "Get:1 https://example.invalid/",
            "Unpacking python3", "Setting up python3", "dotnet-install: Download attempt #1 has failed",
            "dotnet-install: Extracting archive from https://example.invalid/", "dotnet-install: Installed version is 11.0.100"];
        var messages = stages.Select(RuntimeInstallOutput.Describe).ToArray();
        check(messages.All(text => text.Length > 0 && !text.Contains("example.invalid")) && messages.Distinct().Count() == stages.Length,
            "Dependency, download retry, extraction and SDK verification stages produce distinct local messages");
        check(RuntimeInstallOutput.Describe("dotnet-install: Downloaded file size is 1572864 bytes.").Contains($"{1.5:F1} MiB") &&
            RuntimeInstallOutput.Describe("dotnet-install: Downloaded file size is unknown").Length == 0 &&
            RuntimeInstallOutput.Describe("dotnet-install: Downloaded file size is -1 bytes.").Length == 0,
            "Only valid download sizes reported by the SDK installer become progress messages");
    }

    /// <summary>以真实管道的可读字节为界，分别拆开标准输出和错误流中的中文字符。</summary>
    /// <param name="check">验证进度时序、去重和拼行的断言委托。</param>
    /// <returns>进度及命令尾部输出校验任务。</returns>
    static async Task CheckLiveOutputAsync(Action<bool, string> check)
    {
        using var output = new PipeStream();
        using var error = new PipeStream();
        var execution = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var observed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var stages = new List<string>();
        string script = Language.Translate("正在下载 .NET 官方安装脚本", "Downloading the .NET install script");
        string sdk = Language.Translate("正在获取 .NET SDK 版本信息", "Resolving the .NET SDK version");
        byte[] source = Encoding.UTF8.GetBytes("输出分块");
        byte[] warning = Encoding.UTF8.GetBytes("错误分块");
        output.Write("SNET_INSTALL:script\r\n"u8);
        output.Write(source, 0, 1);
        error.Write("SNET_INSTALL:script\rSNET_INSTALL:sdk\n"u8);
        error.Write(warning, 0, 2);
        var reading = RuntimeInstallOutput.FollowAsync(execution.Task, output, error, stage =>
        {
            stages.Add(stage);
            if (stage == sdk)
                observed.TrySetResult();
        }, CancellationToken.None);
        try
        {
            await observed.Task.WaitAsync(TimeSpan.FromSeconds(5));
            check(!reading.IsCompleted && !execution.Task.IsCompleted && output.Length == 0 && error.Length == 0,
                "SSH.NET pipes publish installation stages before the command exits");
            output.Write(source, 1, source.Length - 1);
            error.Write(warning, 2, warning.Length - 2);
            output.Write("\r\ndotnet-install: Attempting to download https://example.invalid/private\r"u8);
            output.Write("dotnet-install: Attempting to download https://example.invalid/other\nunrecognized output"u8);
            error.Write("\nSNET_INSTALL:done"u8);
        }
        finally
        {
            execution.TrySetResult();
        }
        var result = await reading.WaitAsync(TimeSpan.FromSeconds(5));
        check(stages.SequenceEqual([script, sdk, Language.Translate("正在下载 .NET SDK", "Downloading the .NET SDK"),
                Language.Translate("安装命令已执行，等待退出状态", "Waiting for the installer exit status")]),
            "Progress deduplicates CR and LF messages and excludes unknown output and download URLs");
        check(result.Output.StartsWith("输出分块" + Environment.NewLine, StringComparison.Ordinal) &&
            result.Output.EndsWith("unrecognized output", StringComparison.Ordinal) && result.Error == "错误分块" &&
            !result.Output.Contains("SNET_INSTALL:"), "Separate UTF-8 streams preserve split characters and unterminated lines");
    }

    /// <summary>在命令已完成且两路输出量超出诊断上限时，仍能读取最后的失败原因。</summary>
    /// <param name="check">验证诊断长度和末行的断言委托。</param>
    /// <returns>有界诊断校验任务。</returns>
    static async Task CheckDiagnosticsAsync(Action<bool, string> check)
    {
        using var output = new PipeStream();
        using var error = new PipeStream();
        byte[] payload = Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat(new string('x', 1000) + "\n", 9)));
        output.Write(payload);
        error.Write(payload);
        output.Write("last output"u8);
        error.Write("last failure"u8);
        var result = await RuntimeInstallOutput.FollowAsync(Task.CompletedTask, output, error,
            _ => throw new InvalidOperationException("Unknown output was published"), CancellationToken.None);
        check(result.Output.Length <= 4096 && result.Error.Length <= 4096 &&
            result.Output.EndsWith("last output", StringComparison.Ordinal) && result.Error.EndsWith("last failure", StringComparison.Ordinal),
            "Installation failure diagnostics retain bounded stdout and stderr tails");
    }

    /// <summary>命令超时、SSH 取消及正常返回时恰好取消，均不得上报缓冲区内的完成阶段。</summary>
    /// <param name="check">验证原始异常及无尾部通知的断言委托。</param>
    /// <returns>命令中断校验任务。</returns>
    static async Task CheckInterruptionAsync(Action<bool, string> check)
    {
        using var output = new PipeStream();
        using var error = new PipeStream();
        output.Write("SNET_INSTALL:done\n"u8);
        var stages = new List<string>();
        var timeout = new SshOperationTimeoutException("Test timeout");
        try
        {
            await RuntimeInstallOutput.FollowAsync(Task.FromException(timeout), output, error, stages.Add, CancellationToken.None);
            throw new InvalidOperationException("SSH timeout was swallowed");
        }
        catch (SshOperationTimeoutException ex) when (ReferenceEquals(timeout, ex))
        {
            check(stages.Count == 0, "Installation timeout propagates without a final progress notification");
        }
        var cancelled = new CancellationToken(true);
        foreach (var command in new[] { Task.FromCanceled(cancelled), Task.CompletedTask })
        {
            try
            {
                await RuntimeInstallOutput.FollowAsync(command, output, error, stages.Add, cancelled);
                throw new InvalidOperationException("Installation cancellation was swallowed");
            }
            catch (OperationCanceledException ex) when (ex.CancellationToken == cancelled)
            {
                check(stages.Count == 0, command.IsCanceled
                    ? "SSH cancellation suppresses buffered installation progress"
                    : "Cancellation at successful command exit suppresses buffered installation progress");
            }
        }
    }
}
