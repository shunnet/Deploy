using System.Diagnostics;
using System.IO.Compression;
using System.Text.Json;

namespace Snet.Deploy;

/// <summary>
/// 本机发布和 ZIP 校验，发布过程不执行远程命令。
/// </summary>
public static class Package
{
    /// <summary>
    /// 验证压缩包目录、文件大小、入口与运行框架。
    /// </summary>
    /// <param name="file">待验证的 ZIP 路径。</param>
    /// <param name="entry">发布包的入口文件名。</param>
    /// <param name="net">目标 .NET 主版本。</param>
    public static void Check(string file, string entry, int net) => Check(file, entry, net, CancellationToken.None);

    /// <summary>逐项校验压缩包并响应取消。</summary>
    /// <param name="file">ZIP 的完整路径。</param>
    /// <param name="entry">入口文件名。</param>
    /// <param name="net">框架主版本号。</param>
    /// <param name="token">取消校验的令牌。</param>
    /// <returns>运行时清单中包含 ASP.NET Core 依赖时返回真，避免自检重复打开 ZIP。</returns>
    internal static bool Check(string file, string entry, int net, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var zip = ZipFile.OpenRead(file);
        var names = new HashSet<string>(StringComparer.Ordinal);
        var directories = new HashSet<string>(StringComparer.Ordinal);
        long bytes = 0;
        foreach (var f in zip.Entries)
        {
            token.ThrowIfCancellationRequested();
            bool directory = f.FullName.EndsWith('/');
            string n = directory ? f.FullName[..^1] : f.FullName;
            var parts = n.Split('/');
            if (parts[0] is ".snet-version" or ".snet-files.json")
                throw new InvalidDataException(Translate("ZIP 不允许包含部署工具的版本或清单文件", "Reserved deployment file in ZIP"));
            if (n.Contains('\\') || parts.Any(p => p is "" or "." or "..") || n.Contains('\0')
                || ((f.ExternalAttributes >> 16) & 0xf000) == 0xa000 || !names.Add(n) || f.Length > 4L << 30 || (bytes += f.Length) > 8L << 30)
                throw new InvalidDataException(Translate("ZIP 包含不安全路径、重复文件、链接或超出大小限制", "Unsafe ZIP path, duplicate, link or size limit exceeded"));
            if (directory)
                directories.Add(n);
        }
        var entries = names.GetAlternateLookup<ReadOnlySpan<char>>();
        var folders = directories.GetAlternateLookup<ReadOnlySpan<char>>();
        foreach (string name in names)
        {
            token.ThrowIfCancellationRequested();
            for (int slash = name.IndexOf('/'); slash >= 0; slash = name.IndexOf('/', slash + 1))
            {
                var parent = name.AsSpan(0, slash);
                if (entries.Contains(parent) && !folders.Contains(parent))
                    throw new InvalidDataException(Translate("ZIP 中文件与目录同名", "File type conflict in ZIP"));
            }
        }
        if (!names.Contains(entry) || directories.Contains(entry))
            throw new InvalidDataException(Translate("ZIP 根目录未找到 ", "Missing in ZIP root: ") + entry);
        var rc = zip.GetEntry(Path.ChangeExtension(entry, "runtimeconfig.json")) ?? throw new InvalidDataException(Translate("缺少 runtimeconfig.json", "Missing runtimeconfig.json"));
        if (rc.Length > 1024 * 1024)
            throw new InvalidDataException(Translate("运行配置过大", "Runtime config too large"));
        using var stream = rc.Open();
        using var doc = JsonDocument.Parse(stream);
        var options = doc.RootElement.GetProperty("runtimeOptions");
        if (options.GetProperty("tfm").GetString() != "net" + net + ".0")
            throw new InvalidDataException(Translate("发布包目标框架不匹配", "Target framework mismatch"));
        return options.GetRawText().Contains("Microsoft.AspNetCore.App", StringComparison.Ordinal);
    }

    /// <summary>本地缺少 dotnet 时提示安装 SDK 或切换到现有发布包。</summary>
    /// <param name="info">已配置发布参数和输出重定向的进程信息。</param>
    /// <returns>已启动的 dotnet 进程。</returns>
    static Process StartPublisher(ProcessStartInfo info)
    {
        try { return Process.Start(info)!; }
        catch (System.ComponentModel.Win32Exception error) when (error.NativeErrorCode == 2)
        {
            throw new InvalidOperationException(Translate("本机未找到 dotnet，请安装对应 .NET SDK 或选择发布 ZIP。", "Local dotnet missing. Install the matching .NET SDK or select a published ZIP."), error);
        }
    }

    /// <summary>分块排空子进程管道，保留前几条编译错误和末尾输出，单行超长也不会无限累积。</summary>
    /// <param name="reader">来自 dotnet publish 的标准输出或标准错误流。</param>
    /// <returns>有界的诊断文本。</returns>
    internal static async Task<string> ReadDiagnosticsAsync(TextReader reader)
    {
        const int size = 8192;
        var buffer = new char[size];
        var tail = new System.Text.StringBuilder(size * 2);
        var diagnostics = new System.Text.StringBuilder(size);
        var line = new System.Text.StringBuilder();
        void EndLine()
        {
            if (diagnostics.Length < size && line.Length != 0)
            {
                var text = line.ToString();
                if (IsDiagnostic(text))
                    diagnostics.AppendLine(text);
            }
            line.Clear();
        }
        while (await reader.ReadAsync(buffer.AsMemory()).ConfigureAwait(false) is int count && count > 0)
        {
            tail.Append(buffer, 0, count);
            if (tail.Length > size)
                tail.Remove(0, tail.Length - size);
            for (int i = 0; i < count && diagnostics.Length < size; i++)
            {
                if (buffer[i] is '\r' or '\n' || line.Length == 4096)
                    EndLine();
                if (buffer[i] is not ('\r' or '\n'))
                    line.Append(buffer[i]);
            }
        }
        EndLine();
        return diagnostics.Append(tail).ToString();
    }

    /// <summary>识别中英文编译诊断及 NuGet 降级提示。</summary>
    /// <param name="line">一行控制台输出。</param>
    /// <returns>需要优先显示时返回真。</returns>
    static bool IsDiagnostic(string line) => line.Contains("error ", StringComparison.OrdinalIgnoreCase) ||
        line.Contains("error:", StringComparison.OrdinalIgnoreCase) || line.Contains("错误", StringComparison.Ordinal) ||
        line.Contains("NU1605", StringComparison.OrdinalIgnoreCase);

    /// <summary>优先保留发布错误和 NuGet 依赖链，限制写入界面的诊断长度。</summary>
    /// <param name="output">标准输出和错误输出的合并文本。</param>
    /// <returns>包含排查提示的本地发布错误。</returns>
    static string PublishFailure(string output)
    {
        const int limit = 4096;
        var diagnostics = new List<string>();
        using var reader = new StringReader(output);
        while (reader.ReadLine() is { } line && diagnostics.Count < 12)
        {
            if (IsDiagnostic(line))
                diagnostics.Add(line.Trim());
        }
        var detail = diagnostics.Count == 0 ? output[^Math.Min(output.Length, limit)..].Trim()
            : string.Join(Environment.NewLine, diagnostics.Distinct());
        var hint = detail.Contains("NU1605", StringComparison.OrdinalIgnoreCase)
            ? Translate("检测到 NuGet 包降级，请对齐项目直接引用与依赖链要求的版本。", "NuGet downgrade detected. Align direct references with transitive requirements.")
            : "";
        return Translate("本地发布失败，尚未上传。", "Local publish failed before upload.") + hint
            + Environment.NewLine + detail[..Math.Min(detail.Length, limit)];
    }

    /// <summary>
    /// 发布指定项目为 Linux 框架依赖包，或复制已选 ZIP；完成后再次校验。
    /// </summary>
    /// <param name="s">目标配置或待展示的文本。</param>
    /// <param name="work">本次发布的临时工作目录。</param>
    /// <param name="ct">用于中止当前异步操作的令牌。</param>
    /// <returns>校验通过的本地 ZIP 文件路径。</returns>
    public static async Task<string> BuildAsync(Target s, string work, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (SynchronizationContext.Current != null)
            await Task.CompletedTask.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
        s.CheckSource();
        Directory.CreateDirectory(work);
        string zip = Path.Combine(work, "release.zip");
        if (s.IsZip)
        {
            await using var source = new FileStream(s.Source, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, true);
            await using var destination = new FileStream(zip, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, true);
            await source.CopyToAsync(destination, 81920, ct);
        }
        else
        {
            var dir = Path.Combine(work, "publish");
            var psi = new ProcessStartInfo("dotnet")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = System.Text.Encoding.UTF8,
                StandardErrorEncoding = System.Text.Encoding.UTF8,
                WorkingDirectory = Path.GetDirectoryName(Path.GetFullPath(s.Source))!
            };
            psi.Environment["DOTNET_CLI_FORCE_UTF8_ENCODING"] = "1";
            foreach (var a in new[] { "publish", Path.GetFullPath(s.Source), "-f", $"net{s.Net}.0", "-c", "Release", "-r", "linux-" + s.Arch, "--self-contained", "false", "-o", dir })
                psi.ArgumentList.Add(a);
            using var p = StartPublisher(psi);
            var output = ReadDiagnosticsAsync(p.StandardOutput);
            var error = ReadDiagnosticsAsync(p.StandardError);
            try
            {
                await p.WaitForExitAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                // 进程树枚举和终止可能很慢，不在发起取消的 UI 线程上执行。
                try { p.Kill(entireProcessTree: true); }
                catch (InvalidOperationException) when (p.HasExited) { }
                await p.WaitForExitAsync().ConfigureAwait(false);
            }
            await Task.WhenAll(output, error).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            if (p.ExitCode != 0)
                throw new InvalidOperationException(PublishFailure(await output + Environment.NewLine + await error));
            await ZipFile.CreateFromDirectoryAsync(dir, zip, CompressionLevel.Fastest, false, ct);
        }
        ct.ThrowIfCancellationRequested();
        Check(zip, s.Entry, s.Net, ct);
        return zip;
    }
}
