using System.IO.Compression;
using Snet.Deploy;

/// <summary>验证版本目录命名、内嵌命令传输和部署包清单边界，不调用远程服务。</summary>
internal static class ReleasePackageChecks
{
    /// <summary>对照嵌入资源检查压缩传输，并用独立 ZIP 验证文件路径及保留名称。</summary>
    /// <param name="root">本轮测试独占的工作目录。</param>
    /// <param name="check">成功场景断言。</param>
    /// <param name="reject">非法输入断言。</param>
    internal static void Run(string root, Action<bool, string> check, Action<Action, string> reject)
    {
        var target = new Target
        {
            Name = "Test", Project = "Demo", Host = "127.0.0.1", Source = Path.Combine(root, "Demo.csproj"),
            Entry = "Demo.dll", UnitDescription = "测试应用", DotnetPath = "/usr/bin/dotnet"
        };
        CheckBackupRetention(target, check, reject);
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
