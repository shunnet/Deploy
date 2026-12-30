using System.IO.Compression;
using Snet.Deploy;

/// <summary>验证版本目录命名、内嵌命令传输和部署包清单边界，不调用远程服务。</summary>
internal static class ReleasePackageChecks
{
    /// <summary>对照嵌入资源检查压缩传输，并用独立 ZIP 验证文件路径及保留名称。</summary>
    /// <param name="root">本轮测试独占的工作目录。</param>
    /// <param name="check">成功场景断言。</param>
    /// <param name="reject">非法输入断言。</param>
    /// <returns>完成传输格式、部署来源与备份策略检查的任务。</returns>
    internal static async Task RunAsync(string root, Action<bool, string> check, Action<Action, string> reject)
    {
        var target = new Target
        {
            Name = "Test", Project = "Demo", Host = "127.0.0.1", Source = Path.Combine(root, "Demo.csproj"),
            Entry = "Demo.dll", UnitDescription = "测试应用", DotnetPath = "/usr/bin/dotnet"
        };
        CheckBackupRetention(target, check, reject);
        await CheckSourcesAsync(target, root, check);
        using var remote = new Remote(target) { BackupRetentionLimit = Remote.MaximumBackupRetention };
        var prefix = remote.DeploymentVariables("deploy", Guid.NewGuid().ToString("N"), false, "1.0.0") + remote.AdminPrefix();
        var command = Remote.Script("deploy", prefix);
        var data = command.Split("$(echo ", StringSplitOptions.None)[1].Split(" | ", StringSplitOptions.None)[0];
        using var bytes = new MemoryStream(Convert.FromBase64String(data));
        using var gzip = new GZipStream(bytes, CompressionMode.Decompress);
        using var decoded = new StreamReader(gzip);
        using var source = new StreamReader(typeof(Remote).Assembly.GetManifestResourceStream("Snet.Deploy.deploy.sh")!);
        check(command.Length < 32768 && decoded.ReadToEnd() == prefix + source.ReadToEnd().Replace("\r", ""),
            "The compressed SSH command carries the complete release script and UTF-8 settings");
        check(Target.ValidVersion("1.0.0-rc.1+build_42") && Target.ValidVersion(new string('a', 96)) &&
            !Target.ValidVersion("..") && !Target.ValidVersion("v/1") && !Target.ValidVersion(new string('a', 97)),
            "Release versions must be a single bounded directory name");

        var path = Path.Combine(root, "paths.zip");
        foreach (var extra in new[] { "config/.snet-version", ".snet-version", ".snet-files.json",
            ".snet-files.json/config", "models//a.bin", "Demo.dll/config", "Demo.dll/" })
        {
            using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
            {
                zip.CreateEntry("Demo.dll");
                zip.CreateEntry(extra);
                using var writer = new StreamWriter(zip.CreateEntry("Demo.runtimeconfig.json").Open());
                writer.Write("""{"runtimeOptions":{"tfm":"net11.0"}}""");
            }
            if (extra == "config/.snet-version")
            {
                Package.Check(path, "Demo.dll", 11);
                check(true, "Nested application metadata is not reserved");
            }
            else
                reject(() => Package.Check(path, "Demo.dll", 11), "Reject unsafe or conflicting release path " + extra);
            File.Delete(path);
        }
    }

    /// <summary>检查同一主机第二个包失效时，首包尚未安装运行环境；原路径恢复后重试可进入远程阶段。</summary>
    /// <param name="target">仅在测试副本中绑定本地文件的主机。</param>
    /// <param name="root">本轮测试的临时目录。</param>
    /// <param name="check">记录各场景结果的断言。</param>
    /// <returns>不发起 SSH 连接的多包部署检查任务。</returns>
    static async Task CheckSourcesAsync(Target target, string root, Action<bool, string> check)
    {
        string project = Path.Combine(root, "source-first.csproj");
        string archive = Path.Combine(root, "source-second.zip");
        var first = PackageProfile.From(target with { Source = project }, "First");
        var second = PackageProfile.From(target with { Source = archive, Folder = "/opt/snet/second", Service = "second" }, "Second");
        var server = target with { Pin = "local-test", PackageIds = [first.Id, second.Id], ActivePackageId = first.Id };
        int refreshed = 0;
        int runtime = 0;
        var stop = new InvalidOperationException("Stop before SSH");
        Task<string> ProbeAsync(CancellationToken token = default) =>
            PackageRollout.RunTrackedAsync(server, [second, first], (_, _, _, _) =>
            {
                runtime++;
                throw stop;
            }, _ => throw new Exception("Unexpected build"), (_, _) => { }, _ => { }, null, 0, () => refreshed++, token);

        async Task ExpectBlockedAsync(PackageProfile failed, string description)
        {
            int previous = refreshed;
            try { await ProbeAsync(); }
            catch (InvalidOperationException error) when (error.InnerException != stop)
            {
                check(runtime == 0 && refreshed == previous + 1 && error.Message.Contains(failed.Name)
                    && error.Message.Contains(failed.Settings.Source) && server.PackageIds.SequenceEqual([first.Id, second.Id])
                    && server.ActivePackageId == first.Id, description);
                return;
            }
            throw new Exception(description);
        }

        await ExpectBlockedAsync(first, "Missing project blocks deployment without dropping the original binding order");
        await File.WriteAllTextAsync(project, "<Project>");
        await ExpectBlockedAsync(first, "Malformed project blocks runtime installation");
        await File.WriteAllTextAsync(project, "<Project Sdk=\"Microsoft.NET.Sdk.Web\"/>");
        await ExpectBlockedAsync(second, "Missing second ZIP blocks the entire server before installing the first runtime");
        await File.WriteAllTextAsync(archive, "broken");
        await ExpectBlockedAsync(second, "Corrupt ZIP blocks deployment even when the file exists");
        File.Delete(archive);
        using (var zip = ZipFile.Open(archive, ZipArchiveMode.Create))
        {
            zip.CreateEntry("Demo.dll");
            using var writer = new StreamWriter(zip.CreateEntry("Demo.runtimeconfig.json").Open());
            writer.Write("""{"runtimeOptions":{"tfm":"net11.0"}}""");
        }
        bool cancelled = false;
        try { await ProbeAsync(new CancellationToken(true)); }
        catch (OperationCanceledException) { cancelled = true; }
        check(cancelled && refreshed == 4 && runtime == 0, "Cancellation does not mark packages unavailable");
        try { await ProbeAsync(); }
        catch (InvalidOperationException error) when (error.InnerException == stop)
        {
            check(runtime == 1 && refreshed == 4, "Retry reads restored sources and runtime failures do not mark files missing");
            return;
        }
        throw new Exception("Expected runtime callback on retry");
    }

    /// <summary>本地验证传给脚本的备份上限，确保预检和两种回滚都不会触发清理。</summary>
    /// <param name="target">仅用于构造命令的测试目标。</param>
    /// <param name="check">成功场景断言。</param>
    /// <param name="reject">非法输入断言。</param>
    static void CheckBackupRetention(Target target, Action<bool, string> check, Action<Action, string> reject)
    {
        string id = Guid.NewGuid().ToString("N");
        using var original = new Remote(target);
        check(original.DeploymentVariables("deploy", id, false, "").Contains("\nbackupLimit=0\n"),
            "Existing deployments keep automatic backup cleanup off by default");
        foreach (int limit in new[] { 1, 3, 100 })
        {
            using var configured = new Remote(target) { BackupRetentionLimit = limit };
            check(configured.DeploymentVariables("deploy", id, false, "1.0.0").Contains($"\nbackupLimit={limit}\n") &&
                configured.DeploymentVariables("check", id, false, "").Contains("\nbackupLimit=0\n") &&
                configured.DeploymentVariables("rollback", id, false, "").Contains("\nbackupLimit=0\n") &&
                configured.DeploymentVariables("rollback", id, true, "").Contains("\nbackupLimit=0\n"),
                $"Backup limit {limit} is scoped to deployments only");
        }
        foreach (int invalid in new[] { -1, 101 })
            reject(() => { using var session = new Remote(target) { BackupRetentionLimit = invalid }; },
                $"Reject invalid backup limit {invalid} before SSH");
    }
}
