using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Snet.Deploy;

/// <summary>仅在本次测试独占的目录中检查本机完整备份，不访问真实配置和远程主机。</summary>
internal static class WorkspaceBackupChecks
{
    /// <summary>检查预期值并记录已通过的场景。</summary>
    /// <param name="condition">必须成立的条件。</param>
    /// <param name="label">测试名称。</param>
    static void Require(bool condition, string label)
    {
        if (!condition)
            throw new InvalidOperationException(label);
        Console.WriteLine("OK " + label);
    }

    /// <summary>验证明确拒绝非法备份，避免把普通异常当作测试通过。</summary>
    /// <param name="work">执行待拒绝的操作。</param>
    /// <param name="label">测试名称。</param>
    /// <returns>断言通过或失败的任务。</returns>
    static async Task RejectAsync(Func<Task> work, string label)
    {
        try { await work(); }
        catch (InvalidDataException)
        {
            Console.WriteLine("OK " + label);
            return;
        }
        throw new InvalidOperationException(label);
    }

    /// <summary>构造合法的加密封套，验证内部相对路径也必须经过白名单校验。</summary>
    /// <param name="file">隔离目录中的归档文件路径。</param>
    /// <param name="names">拟写入的条目名称。</param>
    static void MakeInvalid(string file, params string[] names)
    {
        using var data = new MemoryStream();
        using var writer = new BinaryWriter(data);
        foreach (var name in names)
        {
            writer.Write(name);
            writer.Write(2);
            writer.Write("{}"u8);
        }
        byte[] encoded = ProtectedData.Protect(data.ToArray(), DataProtectionScope.CurrentUser, "Snet.Deploy.WorkspaceBackup.CurrentUser.v1"u8);
        File.WriteAllBytes(file, [.. "Snet.Deploy.Backup/1\n"u8, .. encoded]);
    }

    /// <summary>检查完整往返、审核后换源、篡改、路径保护、冲突回退和无服务器的设置恢复。</summary>
    /// <param name="root">测试入口创建的临时目录。</param>
    /// <returns>所有场景完成的任务。</returns>
    internal static async Task RunAsync(string root)
    {
        string source = Directory.CreateDirectory(Path.Combine(root, "backup-source")).FullName;
        string target = Directory.CreateDirectory(Path.Combine(root, "backup-target")).FullName;
        string file = Path.Combine(root, "sample.snetbackup");
        var token = CancellationToken.None;
        var server = new Target
        {
            Name = "BackupHost", Project = "Factory", GroupPath = "Devices", Host = "127.0.0.1",
            Source = Path.Combine(root, "absent.zip"), Entry = "QA.dll", Secret = "fixture-login", SudoPassword = "fixture-sudo"
        };
        var profile = PackageProfile.From(server, "FixturePackage");
        server.PackageIds = [profile.Id];
        Config.SaveWorkspace(Path.Combine(source, "servers.json"), [server], [profile]);
        var quick = new QuickCommand { Group = "QA", Name = "Quick", Command = "echo demo", Favorite = true };
        var commands = new QuickCommandStore { Commands = [quick], Pinned = true };
        File.WriteAllText(Path.Combine(source, "commands.json"), JsonSerializer.Serialize(commands));
        var store = new MaintenanceStore(source);
        store.Read();
        var options = new MaintenanceOptions { Tasks = [MaintenanceTask.QuickCommand], PackageId = profile.Id, QuickCommandId = quick.Id };
        store.Save(new MaintenancePreferences { Plans = [new MaintenancePlan("Check", options, 0)] });
        await new ServerViewPreferences(true, [new("Factory", "Devices")]).SaveAsync(Path.Combine(source, "server-view.json"), token);
        await new WorkbenchPreferences { ParallelLimit = 4 }.SaveAsync(Path.Combine(source, "workbench.json"), token);
        File.WriteAllText(Path.Combine(source, "language.json"), """{"LanguageType":"en"}""");
        File.WriteAllText(Path.Combine(source, "skin.json"), """{"SkinType":"Dark"}""");
        string directory = "files/" + new string('D', 64) + ".json";
        await new DirectoryHistory { Stars = ["/opt/test"] }.SaveAsync(Path.Combine(source, directory));
        foreach (var excluded in new[] { "files/fake.json", "files/transfers/abc.json", "network/receipt.json", "maintenance/history.json",
            "private.key", "servers.json.bak", "registrie.ini", "previous/servers.json" })
        {
            var path = Path.Combine(source, excluded);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, "Excluded content");
        }

        await WorkspaceBackup.ExportAsync(source, file, token);
        var plan = await WorkspaceBackup.ReadAsync(file, token);
        Require(plan is { Count: 8, DirectoryCount: 1, PackageCount: 1, ServerCount: 1 } && plan.FileNames.Contains(directory)
            && !Encoding.UTF8.GetString(plan.EncryptedBytes.Span).Contains("FixturePackage"), "local backup encrypts all settings and excludes non-settings");
        byte[] damaged = plan.EncryptedBytes.ToArray();
        damaged[^1] ^= 1;
        File.WriteAllBytes(file, damaged);
        await RejectAsync(() => WorkspaceBackup.ReadAsync(file, token), "damaged account backup refused");
        MakeInvalid(file, "../other.json");
        await RejectAsync(() => WorkspaceBackup.ReadAsync(file, token), "encrypted traversal rejected");
        MakeInvalid(file, "maintenance.json", "maintenance.json");
        await RejectAsync(() => WorkspaceBackup.ReadAsync(file, token), "duplicate encrypted entries rejected");
        await RejectAsync(() => WorkspaceBackup.ExportAsync(source, Path.Combine(source, "files", "unsafe.json"), token),
            "cannot export into active configuration");

        string targetServers = Path.Combine(target, "servers.json");
        string targetMaintenance = Path.Combine(target, "maintenance.json");
        File.WriteAllText(targetServers, "previous");
        File.WriteAllText(targetMaintenance, "locked");
        bool blocked = false;
        using (File.Open(targetMaintenance, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            try { await WorkspaceBackup.RestoreAsync(target, plan, token); }
            catch (IOException) { blocked = true; }
        }
        Require(blocked && File.ReadAllText(targetServers) == "previous" && File.ReadAllText(targetMaintenance) == "locked"
            && !File.Exists(Path.Combine(target, "commands.json")) && !Directory.EnumerateFiles(target, "*.tmp", SearchOption.AllDirectories).Any(),
            "busy configuration rolls back prior replacements and new files");
        string? backup = await WorkspaceBackup.RestoreAsync(target, plan, token);
        Require(backup != null && File.ReadAllText(Path.Combine(target, backup, "servers.json")) == "previous" &&
            plan.FileNames.All(name => File.ReadAllBytes(Path.Combine(target, name)).SequenceEqual(File.ReadAllBytes(Path.Combine(source, name)))),
            "restore uses reviewed bytes and preserves original files");
        var restored = new WorkspaceStore(targetServers).Load();
        var restoredPlan = new MaintenanceStore(target).Read().Plans.Single();
        Require(restored.Servers.Single() is { Secret: "fixture-login", SudoPassword: "fixture-sudo" }
            && restoredPlan.Options.PackageId == restored.Packages.Single().Id
            && restoredPlan.Options.QuickCommandId == QuickCommandStore.Load(Path.Combine(target, "commands.json")).Commands.Single().Id,
            "DPAPI credentials and maintenance references survive restore");

        string minimal = Directory.CreateDirectory(Path.Combine(root, "backup-minimal")).FullName;
        Config.SaveWorkspace(Path.Combine(minimal, "servers.json"), [], []);
        File.WriteAllText(Path.Combine(minimal, "skin.json"), """{"SkinType":"Light"}""");
        await WorkspaceBackup.ExportAsync(minimal, file, token);
        var preferences = await WorkspaceBackup.ReadAsync(file, token);
        await WorkspaceBackup.RestoreAsync(target, preferences, token);
        Require(preferences.Count == 1 && File.ReadAllText(Path.Combine(target, "skin.json")).Contains("Light")
            && new WorkspaceStore(targetServers).Load().Servers.Count == 1, "settings-only restore retains the existing deployment catalog");
        byte[] before = File.ReadAllBytes(file);
        string oversized = Path.Combine(minimal, "workbench.json");
        using (var output = File.Create(oversized))
            output.SetLength(WorkbenchPreferences.MaximumBytes + 1);
        await RejectAsync(() => WorkspaceBackup.ExportAsync(minimal, file, token), "oversized settings refused before archiving");
        File.Delete(oversized);
        File.WriteAllText(Path.Combine(minimal, "maintenance.json"), """{"Concurrency":999}""");
        await RejectAsync(() => WorkspaceBackup.ExportAsync(minimal, file, token), "invalid maintenance options prevent backup replacement");
        File.WriteAllText(Path.Combine(minimal, "commands.json"), """{"Width":1}""");
        await RejectAsync(() => WorkspaceBackup.ExportAsync(minimal, file, token), "invalid command library prevents backup replacement");
        bool cancelled = false;
        try { await WorkspaceBackup.ExportAsync(minimal, file, new CancellationToken(true)); }
        catch (OperationCanceledException) { cancelled = true; }
        Require(cancelled && before.SequenceEqual(File.ReadAllBytes(file)), "cancelled or failed backup retains previous archive");
    }
}
