using System.IO.Compression;
using System.Xml.Linq;
using Snet.Deploy;

/// <summary>在独立临时目录和模拟执行通道验证计划、确认、分批、取消与报告边界。</summary>
internal static class MaintenanceChecks
{
    /// <summary>执行全部离线批量运维回归。</summary>
    /// <param name="root">本轮测试专属目录。</param>
    /// <param name="check">通用断言。</param>
    /// <param name="reject">无效参数必须被拒绝。</param>
    /// <returns>全部场景完成的任务。</returns>
    internal static async Task RunAsync(string root, Action<bool, string> check, Action<Action, string> reject)
    {
        var profile = PackageProfile.From(new Target
        {
            Entry = "App.dll", Source = "fixture.zip", Service = "app", Folder = "/opt/snet/app",
            ListenUrl = "http://0.0.0.0:9000", HealthUrl = "http://127.0.0.1:9000/health"
        }, "App");
        var hosts = Enumerable.Range(1, 6).Select(n => new Target
        {
            Name = $"Node {n}", Project = "Site", Host = "192.0.2." + n, Approved = true, SshVerified = true, Pin = "dummy",
            PackageIds = [profile.Id], State = TargetState.Connected, Secret = "fixture-secret", SudoPassword = "fixture-admin", Key = "fixture-key"
        }).ToArray();
        hosts[1].PackageOverrides = hosts[1].PackageOverrides.Add(profile.Id, new() { Service = "custom", ListenPort = 9100 });
        hosts[2].State = TargetState.Offline;
        hosts[3].PackageIds = [];
        var quick = new QuickCommand { Name = "Ports", AllowBatch = true, Command = "echo {{ServiceUnit}} {{ListenPort}} {{Version}}" };
        var tasks = new MaintenanceOptions { Tasks = [MaintenanceTask.Restart], PackageId = profile.Id, IntervalSeconds = 0 };
        var reservations = new DeploymentReservations();
        var engine = new MaintenanceEngine(hosts, [profile], [quick], true, host => host == hosts[4], reservations);
        var steps = engine.Plan(hosts, tasks);
        check(steps.Count == 6 && steps.Count(s => s.SkipReason.Length > 0) == 3 &&
            steps[0].Command.Contains("app.service") && steps[1].Command.Contains("custom.service") &&
            steps[1].Command.Contains("9100/health") && steps.All(s => s.RequiresConfirmation),
            "Maintenance review respects overrides, service scope, busy/offline/unassigned rows");
        var diagnostic = engine.Plan([hosts[1]], tasks with { Tasks = [MaintenanceTask.Dotnet, MaintenanceTask.Diagnostics] });
        check(Remote.ServiceVariables(diagnostic[1].Target).Contains("service='custom'") &&
            diagnostic[1].Command.Contains("9100/health"), "Diagnostics use the selected effective package after a host-only check");
        CheckVersions(steps, profile.Id, check, reject);
        reject(() => engine.Plan(hosts, tasks with { PackageId = Guid.Empty }), "Maintenance never guesses a service");
        reject(() => engine.Plan([hosts[0] with { }], tasks), "Maintenance rejects stale server objects");
        reject(() => engine.Plan([hosts[0], hosts[0]], tasks), "Maintenance deduplicates targets before dispatch");
        reject(() => engine.Plan(hosts, tasks with { Concurrency = 13 }), "Maintenance enforces concurrency limit");
        reject(() => engine.Plan(hosts, tasks with { Tasks = [MaintenanceTask.Logs], From = DateTimeOffset.Now.AddDays(-9) }), "Journal window is bounded");
        reject(() => engine.Plan(hosts, tasks with { Tasks = [MaintenanceTask.Stop, MaintenanceTask.SystemInfo] }), "Changes cannot hide inside query plans");
        reject(() => engine.Plan(hosts, tasks with { Tasks = [MaintenanceTask.QuickCommand] }), "Command must explicitly allow batch");
        var progress = new MaintenanceProgress();
        try
        {
            await engine.RunAsync(steps, tasks, progress, default);
            throw new Exception("Missing maintenance confirmation");
        }
        catch (InvalidDataException) { check(reservations.Count == 0, "Unconfirmed writes reserve no server"); }
        var commandOptions = tasks with { Tasks = [MaintenanceTask.QuickCommand], QuickCommandId = quick.Id };
        var preview = await engine.PrepareAsync(engine.Plan(hosts, commandOptions), commandOptions, default);
        check(preview[1].Command.Contains("custom.service") && preview[1].Command.Contains("9100") &&
            preview[1].Command.Contains("1.4.2") && !preview[1].Command.Contains("{{"), "Per-host batch command expands actual release preview");
        hosts[1].PackageOverrides = hosts[1].PackageOverrides.Clear();
        await engine.RunAsync(preview, commandOptions, progress, default, true);
        check(progress.Drain().Count(r => r.Status == "skipped") == 4 && reservations.Count == 0, "Changed overrides invalidate confirmed command");
        await CheckSchedulingAsync(hosts, profile, tasks, reservations, check);
        await CheckReportsAsync(root, steps[0], check);
    }

    /// <summary>核对真实摘要、缺失条目与旧版四行返回，防止只比较版本号。</summary>
    /// <param name="steps">同包的多台主机配置。</param>
    /// <param name="id">要比对的部署包。</param>
    /// <param name="check">断言。</param>
    /// <param name="reject">非法协议断言。</param>
    static void CheckVersions(IReadOnlyList<MaintenanceStep> steps, Guid id, Action<bool, string> check,
        Action<Action, string> reject)
    {
        MaintenanceResult Version(int index, string hash) =>
            new(steps[index] with { Task = MaintenanceTask.Versions }, "success", "", TimeSpan.Zero)
            { Release = MaintenanceVersion.Parse("releases/1\n1\n-\n-" + hash) };
        var first = Version(0, "\n" + new string('a', 64));
        var matching = MaintenanceVersion.Compare([first, Version(1, "\n" + new string('a', 64))])[id];
        var different = MaintenanceVersion.Compare([first, Version(1, "\n" + new string('b', 64))])[id];
        var incomplete = MaintenanceVersion.Compare([first, Version(1, "")])[id];
        check(new[] { matching, different, incomplete }.Distinct().Count() == 3, "Release comparison distinguishes mismatching binaries and unavailable data");
        reject(() => MaintenanceVersion.Parse("releases/1\n1\n-\n-\nnot-a-digest"), "Bad digest cannot imply a successful match");
    }

    /// <summary>模拟多个批次的并发边界、未知结果与中断。</summary>
    /// <param name="hosts">测试主机。</param>
    /// <param name="profile">共享包。</param>
    /// <param name="options">写入选项。</param>
    /// <param name="reservations">部署与运维共用的预约表。</param>
    /// <param name="check">测试断言。</param>
    /// <returns>调度回归任务。</returns>
    static async Task CheckSchedulingAsync(Target[] hosts, PackageProfile profile, MaintenanceOptions options,
        DeploymentReservations reservations, Action<bool, string> check)
    {
        hosts[2].State = TargetState.Connected;
        hosts[3].PackageIds = [profile.Id];
        int active = 0, peak = 0, calls = 0;
        var progress = new MaintenanceProgress();
        using var stop = new CancellationTokenSource();
        var engine = new MaintenanceEngine(hosts, [profile], [], true, reservations: reservations)
        {
            Simulation = async (step, token) =>
            {
                calls++;
                peak = Math.Max(peak, Interlocked.Increment(ref active));
                try
                {
                    await Task.Delay(30, token);
                    if (step.Host == hosts[1])
                        throw new InvalidOperationException("fixture failure");
                    if (step.Host == hosts[2])
                        throw new TimeoutException();
                    return "success";
                }
                finally { Interlocked.Decrement(ref active); }
            }
        };
        options = options with { Concurrency = 2 };
        var steps = engine.Plan(hosts, options);
        var run = engine.RunAsync(steps, options, progress, default, true);
        check(reservations.Count == hosts.Length && engine.Plan(hosts, options).All(s => s.SkipReason.Length > 0), "Reservations protect even pending batches");
        await run;
        var result = progress.Drain().ToArray();
        check(calls == 2 && peak == 2 && result.Count(r => r.Status == "failed") == 1 && result.Count(r => r.Status == "skipped") == 4,
            "At most two jobs run and failure stops subsequent batches");
        await engine.RunAsync(steps, options with { StopOnFailure = false }, progress, default, true);
        result = progress.Drain().ToArray();
        check(result.Count(r => r.Status == "unknown") == 1 && result.Count(r => r.Status == "skipped") == 2,
            "Unknown write outcome halts next batch even when continue is enabled");
        var disconnected = new MaintenanceEngine(hosts, [profile], [], true, reservations: reservations)
        {
            Simulation = (_, _) => throw new System.Net.Sockets.SocketException((int)System.Net.Sockets.SocketError.ConnectionReset)
        };
        var single = options with { Concurrency = 1, StopOnFailure = false };
        await disconnected.RunAsync(disconnected.Plan(hosts, single), single, progress, default, true);
        result = progress.Drain().ToArray();
        check(result.Count(r => r.Status == "unknown") == 1 && result.Count(r => r.Status == "skipped") == hosts.Length - 1 &&
            reservations.Count == 0, "Connection reset during a write requires review and stops later batches");
        run = engine.RunAsync(steps, options, progress, stop.Token, true);
        stop.Cancel();
        await run;
        result = progress.Drain().ToArray();
        check(result.Length == hosts.Length && result.All(r => r.Status is "unknown" or "canceled") &&
            reservations.Count == 0 && active == 0, "Cancellation leaves one final status per job and releases all reservations");
        var read = options with { Tasks = [MaintenanceTask.SystemInfo, MaintenanceTask.Resources], StopOnFailure = false };
        await engine.RunAsync(engine.Plan(hosts, read), read, progress, default);
        check(progress.Drain().Count() == hosts.Length * 2 && peak == 2, "Read-only suites preserve per-host serial execution");
    }

    /// <summary>检查归档内容、敏感字段、XML 安全及取消写入。</summary>
    /// <param name="root">隔离目录。</param>
    /// <param name="step">带有测试凭据的步骤。</param>
    /// <param name="check">断言。</param>
    /// <returns>文件校验完成的任务。</returns>
    static async Task CheckReportsAsync(string root, MaintenanceStep step, Action<bool, string> check)
    {
        var result = new MaintenanceResult(step, "success",
            "=2+3\nfixture-secret fixture-admin fixture-key\nAuthorization: Bearer concealed\n中文测试\u0001\n-----BEGIN PRIVATE KEY-----\nhidden\n-----END PRIVATE KEY-----", TimeSpan.Zero);
        var file = Path.Combine(root, "batch.zip");
        await MaintenanceReport.ExportAsync(file, [result], default);
        using (var archive = ZipFile.OpenRead(file))
        {
            using var input = archive.Entries.Single(item => item.FullName.EndsWith(".txt")).Open();
            using var reader = new StreamReader(input);
            var log = await reader.ReadToEndAsync();
            check(log.Contains("中文测试") && !log.Contains("fixture-") && !log.Contains("concealed") &&
                !log.Contains("hidden") && !log.Contains('\u0001'), "ZIP cleans secrets, private keys and invalid control characters");
            using var summary = archive.GetEntry("summary.xlsx")!.Open();
            using var workbook = new ZipArchive(summary);
            using var sheet = workbook.GetEntry("xl/worksheets/sheet1.xml")!.Open();
            var xml = XDocument.Load(sheet);
            check(!xml.ToString().Contains("fixture-") && xml.ToString().Contains("=2+3") &&
                !xml.Descendants().Any(node => node.Name.LocalName == "f"), "XLSX contains text cells, never formulas or credentials");
        }
        var original = await File.ReadAllBytesAsync(file);
        try { await MaintenanceReport.ExportAsync(file, [result], new CancellationToken(true)); }
        catch (OperationCanceledException) { }
        var after = await File.ReadAllBytesAsync(file);
        check(original.SequenceEqual(after), "Interrupted report export preserves original file");
    }
}
