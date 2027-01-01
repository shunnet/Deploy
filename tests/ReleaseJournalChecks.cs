using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Snet.Deploy;

namespace Snet.Deploy;

/// <summary>在临时目录验证发布单持久化、重启读取及续发范围，不连接远程主机。</summary>
internal static class ReleaseJournalChecks
{
    /// <summary>构造两个关联包和一台具有独立 SSH 身份的主机，重启时沿用原包编号。</summary>
    /// <param name="webId">应用包的稳定编号。</param>
    /// <param name="workerId">工作服务包的稳定编号。</param>
    /// <returns>不含真实地址或凭据的测试配置。</returns>
    static (Target Host, PackageProfile Web, PackageProfile Worker) Fixture(Guid webId, Guid workerId)
    {
        var settings = new Target
        {
            Source = "fixture-source.zip", Entry = "Demo.dll", Service = "web", Folder = "/opt/site/web",
            EnvironmentLines = "SITE=fixture-site", Arguments = "--site fixture-argument"
        };
        var web = PackageProfile.From(settings, "Web application", webId);
        var worker = PackageProfile.From(settings with { Service = "worker", Folder = "/opt/site/worker" }, "Worker", workerId);
        var host = new Target
        {
            Name = "fixture-station", Project = "fixture-project", Host = "deploy.invalid", Pin = "fixture-fingerprint",
            Key = "fixture-key-path", Secret = "fixture-ssh-password", SudoPassword = "fixture-sudo-password",
            PackageIds = [webId, workerId]
        };
        return (host, web, worker);
    }

    /// <summary>实际写入发布单、准备状态和并发完成记录，模拟一个完成主机及一个断线主机。</summary>
    /// <param name="check">入口提供的断言。</param>
    /// <returns>包括子进程退出及临时目录清理的测试任务。</returns>
    internal static async Task RunAsync(Action<bool, string> check)
    {
        var root = Directory.CreateTempSubdirectory("snet-release-");
        try
        {
            var (host, web, worker) = Fixture(Guid.NewGuid(), Guid.NewGuid());
            var done = host with { Host = "done.invalid", PackageIds = [web.Id] };
            var journal = new ReleaseJournal(root.FullName);
            var plan = new ReleaseRun(Guid.NewGuid(), DateTimeOffset.UtcNow, DeploymentMode.Auto,
                [ReleaseTask.Create(done, web), ReleaseTask.Create(host, web), ReleaseTask.Create(host, worker)]);
            await journal.CreateAsync(plan);
            var initial = (await journal.ReadAsync(default)).Runs.Single();
            check(initial.Remaining == 3 && initial.Tasks.All(t => t.Stage == ReleaseStep.Queued),
                "All hosts and packages are durable before dispatch");
            var session = new ReleaseSession(plan, journal, default);
            var target = worker.Bind(host);
            var previous = Guid.NewGuid();
            string file = CreateZip(root.FullName, "initial");
            await session.PrepareAsync(target, file, previous, default);
            var prepared = session.Get(target);
            check(prepared.Stage == ReleaseStep.Prepared && prepared.Digest.Length == 64 && prepared.Previous == previous,
                "Preparation records the package fingerprint and prior remote receipt");
            var applying = prepared with { Stage = ReleaseStep.Applying, Operation = Guid.NewGuid() };
            await Task.WhenAll(session.RecordAsync(plan.Tasks[0] with { Stage = ReleaseStep.Completed, Operation = Guid.NewGuid() }),
                session.RecordAsync(plan.Tasks[1] with { Stage = ReleaseStep.Completed, Operation = Guid.NewGuid() }),
                session.RecordAsync(applying));
            string directory = Path.Combine(root.FullName, "deployments", plan.Id.ToString("N"));
            string[] files = Directory.GetFiles(directory);
            string[] sensitive = [host.Secret, host.SudoPassword, host.Pin, host.Key, worker.Settings.Source,
                worker.Settings.Arguments, worker.Settings.EnvironmentLines];
            string json = JsonSerializer.Serialize(plan);
            string[] markers = [.. sensitive, host.Host, host.Name, worker.Name, applying.Digest];
            check(!sensitive.Any(value => json.Contains(value, StringComparison.Ordinal)) &&
                files.Length == 4 && files.All(path => Path.GetExtension(path) == ".bin" &&
                    !markers.Any(File.ReadAllText(path, Encoding.UTF8).Contains)),
                "Release metadata excludes credentials and startup values, with no plaintext or temporary records on disk");
            await StartReaderAsync(root.FullName);
            check(true, "A fresh process skips completed hosts and packages and keeps the unconfirmed operation");
            var restored = (await new ReleaseJournal(root.FullName).ReadAsync(default)).Runs.Single();
            check(restored.Tasks.SequenceEqual(plan.Tasks) && restored.Remaining == 1,
                "Replacing one checkpoint preserves concurrent completions and the original operation identifiers");
            CheckScope(restored, host, web, worker, check);
            CheckHistory(restored, check);
            CheckReceipts(applying, check);

            var reopened = new ReleaseSession(restored, journal, default);
            try
            {
                await reopened.PrepareAsync(target, CreateZip(root.FullName, "changed"), previous, default);
                throw new Exception("Changed binary accepted after restart");
            }
            catch (InvalidDataException)
            {
                check((await journal.ReadAsync(default)).Runs.Single().Tasks[2] == applying,
                    "Changed package content cannot overwrite an unconfirmed operation");
            }
            await CheckInvalidAsync(journal, directory, restored, check);
            await CheckLinkedParentAsync(root.FullName, restored, check);
        }
        finally { root.Delete(true); }
    }

    /// <summary>以相同条目名写入不同内容，确保指纹校验基于实际字节。</summary>
    /// <param name="root">本次隔离测试目录。</param>
    /// <param name="value">样本标识及测试内容。</param>
    /// <returns>已关闭的临时压缩包路径。</returns>
    static string CreateZip(string root, string value)
    {
        string path = Path.Combine(root, value + ".zip");
        using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
        using var writer = new StreamWriter(archive.CreateEntry("Demo.dll").Open());
        writer.Write(value);
        return path;
    }

    /// <summary>兼容应用宿主和 dotnet 直接运行，设置超时并回收本次启动的读取进程。</summary>
    /// <param name="root">仅读取当前测试创建的临时发布目录。</param>
    /// <returns>子进程成功退出后完成的任务。</returns>
    static async Task StartReaderAsync(string root)
    {
        var start = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false, CreateNoWindow = true };
        if (Path.GetFileNameWithoutExtension(start.FileName).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            start.ArgumentList.Add(typeof(ReleaseJournalChecks).Assembly.Location);
        start.ArgumentList.Add("--release-journal-check");
        start.ArgumentList.Add(root);
        using var child = Process.Start(start) ?? throw new InvalidOperationException("Cannot start release journal reader");
        try { await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(30)); }
        finally
        {
            if (!child.HasExited)
            {
                child.Kill();
                await child.WaitForExitAsync();
            }
        }
        if (child.ExitCode != 0)
            throw new InvalidOperationException($"Release journal reader exited with {child.ExitCode}");
    }

    /// <summary>子进程只读入口，完全通过磁盘还原任务和主机绑定，不接收父进程内存状态。</summary>
    /// <param name="root">父进程创建的临时目录。</param>
    /// <returns>读取、筛选及核对任务。</returns>
    internal static async Task CheckRestartAsync(string root)
    {
        var journal = new ReleaseJournal(root);
        var (runs, invalid) = await journal.ReadAsync(default);
        var run = runs.Single();
        var (host, web, worker) = Fixture(run.Tasks[1].PackageId, run.Tasks[2].PackageId);
        var extra = PackageProfile.From(web.Settings with { Service = "later", Folder = "/opt/site/later" }, "Added later");
        host.PackageIds = [extra.Id, worker.Id, web.Id];
        var targets = run.Resolve([host], [extra, worker, web]);
        var session = new ReleaseSession(run, journal, default);
        var step = session.Get(worker.Bind(host));
        if (invalid != 0 || run.Remaining != 1 || !ReferenceEquals(targets.Single(), host) ||
            session.Select(host, [extra, worker, web]).Single().Id != worker.Id ||
            step.Stage != ReleaseStep.Applying || step.Operation == Guid.Empty || step.Previous == Guid.Empty)
            throw new InvalidDataException("Unexpected restart scope or missing receipt");
    }

    /// <summary>主机或生效配置发生变化时拒绝续发；仅轮换凭据不影响原任务。</summary>
    /// <param name="run">从磁盘读回的发布单。</param>
    /// <param name="host">原主机。</param>
    /// <param name="web">已完成的应用包。</param>
    /// <param name="worker">待确认的工作服务包。</param>
    /// <param name="check">入口提供的断言。</param>
    static void CheckScope(ReleaseRun run, Target host, PackageProfile web, PackageProfile worker, Action<bool, string> check)
    {
        var rotated = host with { Secret = "rotated", SudoPassword = "rotated-admin", SessionId = Guid.NewGuid() };
        check(ReferenceEquals(run.Resolve([rotated], [worker]).Single(), rotated),
            "Session and password rotation do not reintroduce completed packages");
        (Target[] Hosts, PackageProfile[] Packages)[] changes =
        [
            ([], [worker]),
            ([host, host with { SessionId = Guid.NewGuid() }], [worker]),
            ([host with { Port = 2222 }], [worker]),
            ([host with { Pin = "different" }], [worker]),
            ([host with { Project = "different" }], [worker]),
            ([host with { PackageIds = [web.Id] }], [worker]),
            ([host with { PackageOverrides = host.PackageOverrides.Add(worker.Id, new() { Service = "replaced" }) }], [worker]),
            ([host], [worker with { Id = Guid.NewGuid() }]),
            ([host], [worker with { Settings = worker.Settings with { Folder = "/opt/site/other" } }])
        ];
        foreach (var (hosts, packages) in changes)
        {
            try { run.Resolve(hosts, packages); }
            catch (InvalidOperationException) { continue; }
            throw new Exception("Changed or ambiguous release target accepted");
        }
        check(true, "Resume refuses missing or duplicate hosts, changed pin, port, project, binding, override and package");
    }

    /// <summary>只允许继续最近且仍有未完成步骤的发布单。筛选历史时仍保留后来完成的覆盖关系。</summary>
    /// <param name="run">带未确认操作的原始发布单。</param>
    /// <param name="check">入口提供的断言。</param>
    static void CheckHistory(ReleaseRun run, Action<bool, string> check)
    {
        var completed = run with { Id = Guid.NewGuid(), Started = run.Started.AddMinutes(2),
            Tasks = [run.Tasks[2] with { Stage = ReleaseStep.Completed }] };
        var independent = run with { Id = Guid.NewGuid(), Started = run.Started.AddMinutes(1),
            Tasks = [run.Tasks[1] with { Stage = ReleaseStep.Failed }] };
        ReleaseRun[] history = [completed, independent, run];
        var retry = new ReleaseBoardModel(history, retry: true, readOnly: false);
        check(retry.Runs.SequenceEqual([independent, run]) && retry.CanResume && retry.Selected == independent &&
            retry.Items.Cast<ReleaseTask>().Single().Stage == ReleaseStep.Failed,
            "Retry hides completed releases and allows independent unfinished packages on the same server");
        retry.Selected = run;
        var readOnly = new ReleaseBoardModel(history, retry: false, readOnly: true) { Selected = independent };
        check(!retry.CanResume && !readOnly.CanResume && readOnly.Runs.Length == 3 &&
            ReleaseBoardModel.Resumable([independent, run]).SetEquals([independent.Id, run.Id]),
            "Newer completions block stale retries, completed steps do not block other pending packages, read-only stays locked");
        var preview = new ReleaseBoardModel("fixture", new DeploymentDiff([], 10, 5));
        check(!preview.History && !preview.CanResume && preview.Selected == null && preview.Runs.Length == 0,
            "A difference preview cannot resume a deployment");
    }

    /// <summary>只接受格式完整且状态一致的回执，待恢复编号不能用作完成凭证。</summary>
    /// <param name="step">断线前最后一个本地检查点。</param>
    /// <param name="check">入口提供的断言。</param>
    static void CheckReceipts(ReleaseTask step, Action<bool, string> check)
    {
        var id = step.Operation.ToString("N");
        var pending = ReleaseInspection.Parse($"SNET_INSPECT pending - {id}\r\ncurrent=fixture\r\n");
        var clean = ReleaseInspection.Parse($"SNET_INSPECT clean {id} - {id}");
        var stopped = ReleaseInspection.Parse($"SNET_INSPECT clean - - {id}");
        check(stopped.Head == step.Operation && stopped.Receipt == Guid.Empty &&
            ReleaseInspection.Parse("SNET_INSPECT clean - - -").Head == Guid.Empty,
            "Stopped services retain their head without being reported as verified");
        check(pending.Pending == step.Operation && pending.Receipt == Guid.Empty && pending.Detail == "current=fixture" &&
            clean.Pending == Guid.Empty && clean.Receipt == step.Operation && clean.Receipt != step.Previous &&
            new[] { "busy", "manual" }.All(state => ReleaseInspection.Parse($"SNET_INSPECT {state} - -").Receipt == Guid.Empty),
            "Only a verified clean receipt can identify a completed operation");
        string[] invalid = ["", "unrecognized - -", "clean -", "clean - - extra", "pending - -", "clean invalid -",
            $"clean {Guid.Empty:N} - -", $"clean - {id} -", $"pending {id} {id}", $"busy {id} -", $"manual - {id}",
            "clean - -", $"clean {id} - -", $"clean {id} - {step.Previous:N}", "busy - - -"];
        foreach (var line in invalid)
        {
            try { ReleaseInspection.Parse("SNET_INSPECT " + line); }
            catch (InvalidDataException) { continue; }
            throw new Exception("Malformed or contradictory receipt accepted");
        }
        check(true, "Missing, contradictory and malformed deployment receipts are rejected");
    }

    /// <summary>隔离截断、跨任务替换及绑定错误的检查点，取消读取不会改写完好记录。</summary>
    /// <param name="journal">临时发布存储。</param>
    /// <param name="directory">原发布单目录。</param>
    /// <param name="valid">已知完好的发布单。</param>
    /// <param name="check">入口提供的断言。</param>
    /// <returns>验证损坏及取消路径的任务。</returns>
    static async Task CheckInvalidAsync(ReleaseJournal journal, string directory, ReleaseRun valid, Action<bool, string> check)
    {
        var truncated = valid with { Id = Guid.NewGuid() };
        var copied = valid with { Id = Guid.NewGuid() };
        var changed = valid with { Id = Guid.NewGuid() };
        var missing = valid with
        {
            Id = Guid.NewGuid(),
            Tasks = [valid.Tasks[0] with { Stage = ReleaseStep.Queued, Operation = Guid.Empty }, valid.Tasks[1]]
        };
        await Task.WhenAll(journal.CreateAsync(truncated), journal.CreateAsync(copied), journal.CreateAsync(changed),
            journal.CreateAsync(missing));
        string parent = Path.GetDirectoryName(directory)!;
        File.WriteAllBytes(Path.Combine(parent, truncated.Id.ToString("N"), "plan.bin"), Array.Empty<byte>());
        File.Copy(Path.Combine(directory, "2.bin"), Path.Combine(parent, copied.Id.ToString("N"), "2.bin"), true);
        string missingPath = Path.Combine(parent, missing.Id.ToString("N"), "0.bin");
        await journal.SaveAsync(missing.Id, 0, valid.Tasks[0]);
        check((await journal.ReadAsync(default)).Runs.Single(run => run.Id == missing.Id).Remaining == 0,
            "Completed checkpoint overrides the original queued item");
        File.Delete(missingPath);
        try
        {
            await journal.CreateAsync(missing);
            throw new Exception("Creating an existing plan replaced its missing checkpoint");
        }
        catch (InvalidDataException) { }
        check(!File.Exists(missingPath), "A missing completed checkpoint cannot be recreated as queued");
        await journal.SaveAsync(changed.Id, 2, changed.Tasks[2] with { Settings = "different" });
        try
        {
            await journal.ReadAsync(new CancellationToken(true));
            throw new Exception("Cancelled history read completed normally");
        }
        catch (OperationCanceledException) { }
        var (survivors, invalid) = await journal.ReadAsync(default);
        check(survivors.Single().HasHistoryGap && !ReleaseBoardModel.Resumable(survivors).Contains(valid.Id),
            "A newer unreadable plan prevents unsafe resume of older work");
        check(invalid == 4 && survivors.Single().Id == valid.Id && survivors.Single().Tasks.SequenceEqual(valid.Tasks),
            "Cancelled read leaves valid history intact and missing, corrupt, copied or mismatched records are isolated");
    }

    /// <summary>通过临时目录联接验证创建和替换都在写入前拒绝链接父目录。</summary>
    /// <param name="root">仅供本次测试使用的临时目录。</param>
    /// <param name="plan">已通过本机解密和身份核对的发布单。</param>
    /// <param name="check">入口提供的断言。</param>
    /// <returns>联接创建、检查及回收任务。</returns>
    static async Task CheckLinkedParentAsync(string root, ReleaseRun plan, Action<bool, string> check)
    {
        string direct = Directory.CreateDirectory(Path.Combine(root, "direct-root")).FullName;
        string link = Path.Combine(root, "linked-root");
        // Windows 目录联接不依赖开发者模式。命令只有固定文件名，工作目录由进程参数传递。
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"), "/d /c mklink /J linked-root direct-root")
        {
            UseShellExecute = false,
            WorkingDirectory = root,
            CreateNoWindow = true,
            RedirectStandardOutput = true
        };
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Cannot create a test junction");
        await process.WaitForExitAsync();
        if (process.ExitCode != 0 || !Directory.Exists(link))
            throw new IOException("Test junction unavailable");
        try
        {
            var journal = new ReleaseJournal(link);
            try
            {
                await journal.CreateAsync(plan);
                throw new Exception("A linked ancestor was accepted for a new release");
            }
            catch (InvalidDataException) { }
            check(!Directory.Exists(Path.Combine(direct, "deployments")), "Creating a release does not traverse linked parents");
            var original = new ReleaseJournal(direct);
            await original.CreateAsync(plan);
            try
            {
                await journal.SaveAsync(plan.Id, 0, plan.Tasks[0] with { Stage = ReleaseStep.Queued });
                throw new Exception("A linked ancestor was accepted for checkpoint replacement");
            }
            catch (InvalidDataException) { }
            check((await original.ReadAsync(default)).Runs.Single().Tasks.SequenceEqual(plan.Tasks),
                "A linked parent cannot redirect checkpoint writes");
        }
        finally { Directory.Delete(link); }
    }
}
