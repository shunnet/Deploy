using Snet.Deploy;

/// <summary>用临时文件和合成服务器回归发布策略、工作台选择、损坏保护及取消。</summary>
internal static class WorkbenchPreferenceChecks
{
    /// <summary>验证一项工作台偏好行为。</summary>
    /// <param name="condition">通过条件。</param>
    /// <param name="name">回归项名称。</param>
    static void Require(bool condition, string name)
    {
        if (!condition)
            throw new InvalidOperationException(name);
        Console.WriteLine("OK " + name);
    }

    /// <summary>检查越界配置是否被拒绝，避免应用未校验的备份清理设置。</summary>
    /// <param name="preferences">故意越界的工作台偏好。</param>
    /// <returns>明确拒绝时返回真。</returns>
    static bool Rejected(WorkbenchPreferences preferences)
    {
        try { preferences.Validate(); }
        catch (InvalidDataException) { return true; }
        return false;
    }

    /// <summary>校验重启前后的配置往返，只访问调用方提供的隔离目录。</summary>
    /// <param name="root">临时根目录。</param>
    /// <returns>全部偏好验证完成的任务。</returns>
    internal static async Task RunAsync(string root)
    {
        string file = Path.Combine(root, "preferences", "workbench.json");
        var defaults = await WorkbenchPreferences.LoadAsync(file, CancellationToken.None);
        Require(defaults is { ParallelLimit: 2, StopAfterFailure: true, AutoCleanBackups: false, BackupRetentionCount: 3,
            Tab: 1, FilterLog: false, Project: "", SelectedServer: "", ActivePackages.Count: 0 } && !File.Exists(file),
            "first run preserves rollout defaults and opens no session");

        var first = PackageProfile.From(new Target { Service = "primary" }, "Main");
        var second = PackageProfile.From(new Target { Service = "secondary" }, "Worker");
        var server = first.Bind(new Target
        {
            Name = "Monitor", Project = "Line", Host = "192.0.2.7", User = "tester", Secret = "never-export",
            PackageIds = [first.Id, second.Id]
        });
        string key = WorkbenchPreferences.ServerKey(server);
        var desired = new WorkbenchPreferences
        {
            ParallelLimit = 12, StopAfterFailure = false, AutoCleanBackups = true, BackupRetentionCount = 100,
            WindowWidth = 1330, WindowHeight = 825, Maximized = true,
            Project = "Line", Tab = 6, FilterLog = true, SelectedServer = key, ActivePackages = { [key] = second.Id }
        };
        await desired.SaveAsync(file, CancellationToken.None);
        string text = await File.ReadAllTextAsync(file);
        Require(!text.Contains(server.Host) && !text.Contains(server.Secret) && !text.Contains(server.User),
            "workbench selections omit credentials and endpoint text");
        var restored = await WorkbenchPreferences.LoadAsync(file, CancellationToken.None);
        Require(restored is { WindowWidth: 1330, WindowHeight: 825, Maximized: true } &&
            Rejected(restored with { WindowWidth = double.NaN }) && Rejected(restored with { WindowHeight = -1 }),
            "workbench restores window bounds and rejects invalid sizes");
        Require(restored is { ParallelLimit: 12, StopAfterFailure: false, AutoCleanBackups: true, BackupRetentionCount: 100,
            Project: "Line", Tab: 6, FilterLog: true } && restored.SelectedServer == key && restored.ActivePackages[key] == second.Id,
            "project, disk tab, log filter and rollout preferences persist");
        var changed = server with { SessionId = Guid.NewGuid(), Host = "192.0.2.8" };
        var servers = new List<Target> { changed, server with { SessionId = Guid.NewGuid() } };
        var selected = restored.RestoreSelection(servers, [first, second]);
        Require(ReferenceEquals(servers[0], changed) && ReferenceEquals(servers[1], selected) &&
            selected is { Service: "secondary", SshVerified: false } && selected.PackageIds.SequenceEqual(server.PackageIds),
            "restart restores the correct service without changing order or authenticating");
        Require(restored.RestoreSelection([changed], [first, second]) == null &&
            restored.RestoreSelection([server with { PackageIds = [first.Id] }], [first, second])?.ActivePackageId == first.Id &&
            restored.RestoreSelection([server], [first])?.ActivePackageId == first.Id,
            "missing servers, detached packages and deleted packages fall back safely");
        Require(Rejected(desired with { ParallelLimit = 0 }) && Rejected(desired with { ParallelLimit = 13 }) &&
            Rejected(desired with { BackupRetentionCount = 0 }) && Rejected(desired with { BackupRetentionCount = 101 }) &&
            Rejected(desired with { Tab = 7 }) && Rejected(desired with { SelectedServer = "invalid" }) &&
            Rejected(desired with { ActivePackages = new() { [key] = Guid.Empty } }), "reject invalid workspace policies and selection keys");
        try { await defaults.SaveAsync(file, new CancellationToken(true)); }
        catch (OperationCanceledException) { }
        Require(await File.ReadAllTextAsync(file) == text && !Directory.EnumerateFiles(Path.GetDirectoryName(file)!, "*.tmp").Any(),
            "cancelled workspace preference save leaves the previous file intact");
        await File.WriteAllTextAsync(file, """{"AutoCleanBackups":true,"BackupRetentionCount":-1}""");
        try
        {
            await WorkbenchPreferences.LoadAsync(file, CancellationToken.None);
            throw new InvalidOperationException("Unsafe rollout was accepted");
        }
        catch (InvalidDataException) { Console.WriteLine("OK corrupt workbench preferences rejected before use"); }
    }
}
