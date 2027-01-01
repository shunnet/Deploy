using System.IO.Compression;
using Snet.Deploy;

/// <summary>
/// 在独立临时目录验证配置交换、打包、采样和可选的本机 SSH 测试端点。
/// </summary>
internal static class Program
{
    /// <summary>执行断言，不依赖测试框架或外部服务器。</summary>
    /// <param name="condition">需要满足的断言。</param>
    /// <param name="description">失败时显示的条件名称。</param>
    static void Require(bool condition, string description)
    {
        if (!condition)
            throw new Exception(description);
        Console.WriteLine("OK " + description);
    }
    /// <summary>确认非法输入被校验逻辑拒绝。</summary>
    /// <param name="action">待执行的无副作用校验。</param>
    /// <param name="label">场景说明。</param>
    static void Reject(Action action, string label)
    {
        try
        {
            action();
        }
        catch (Exception ex) when (ex is InvalidDataException or FileNotFoundException) { Console.WriteLine("OK " + label); return; }
        throw new Exception(label);
    }
    /// <summary>执行回归并清理本次创建的临时资源。</summary>
    /// <param name="args">可选参数为本机隔离 SSH 测试服务端口，或临时产物目录专用的 --tree-check。</param>
    /// <returns>包含发布、压缩和传输检查的异步任务。</returns>
    static async Task Main(string[] args)
    {
        if (args is ["--release-journal-check", var journalRoot])
        {
            await ReleaseJournalChecks.CheckRestartAsync(journalRoot);
            return;
        }
        if (args is ["--tree-check"])
        {
            ServerTreePersistenceChecks.Run();
            return;
        }
        var root = Directory.CreateTempSubdirectory("snet-check-");
        try
        {
            LocalizationChecks.Run(Require);
            await DeploymentDiffChecks.RunAsync();
            await ServiceDiagnosticChecks.RunAsync(Require);
            await ReleaseJournalChecks.RunAsync(Require);
            NetworkInventoryChecks.Run();
            await ReleasePackageChecks.RunAsync(root.FullName, Require, Reject);
            PackageSourceChecks.Run(root.FullName, Require, Reject);
            PackageVisitChecks.Run(Require);
            await TrayPreferenceChecks.RunAsync(root.FullName, Require);
            TrayPlacementChecks.Run(Require);
            await TrayTaskChecks.RunAsync(Require);
            await PackageOverrideChecks.RunAsync(root.FullName, Require, Reject);
            await QuickCommandChecks.RunAsync();
            await MaintenanceChecks.RunAsync(root.FullName, Require, Reject);
            await MaintenanceUiChecks.RunAsync(root.FullName, Require, Reject);
            DeploymentDetailChecks.Run(Require, Reject);
            await RuntimeInstallOutputChecks.RunAsync(Require);
            DiskInventoryChecks.Run(Require);
            await DiskRecoveryChecks.RunAsync(Require);
            await FileDisconnectChecks.RunAsync(Require);
            await SshSocketBridgeChecks.RunAsync(Require);
            await SshHeartbeatChecks.RunAsync(Require);
            LocalNetworkMonitorChecks.Run(Require);
            VolumeMountChecks.Run();
            await UploadSpaceChecks.RunAsync();
            NetworkAddressChecks.Run();
            await NetworkChangeChecks.RunAsync(root.FullName);
            await TerminalChecks.RunAsync();
            await UiCancellationChecks.RunAsync();
            DeploymentLogChecks.Run();
            RemoteFileChecks.Run();
            FileDialogChecks.Run();
            await DirectoryHistoryChecks.RunAsync(root.FullName);
            TransferJournalChecks.Run();
            await TransferResumeChecks.RunAsync();
            await FileTransferChecks.RunAsync();
            var file = Path.Combine(root.FullName, "Demo.csproj");
            var server = new Target
            {
                Name = "Test",
                Project = "Demo",
                Host = "127.0.0.1",
                Entry = "Demo.dll",
                Source = file,
                Key = "secret-path",
                Secret = "secret-value",
                SudoPassword = "secret-admin",
                DotnetPath = "/usr/share/dotnet/dotnet",
                ListenUrl = "http://127.0.0.1:7000",
                Arguments = "--environment Production",
                Pin = "secret-pin",
                Approved = true
            };
            await WorkspaceChecks.RunAsync(root.FullName, server);
            await GroupChecks.RunAsync(root.FullName, server);
            GroupActionChecks.Run(server);
            ServerTreeChangeChecks.Run(Require);
            await WorkbenchPreferenceChecks.RunAsync(root.FullName);
            await WorkspaceBackupChecks.RunAsync(root.FullName);
            var first = PackageProfile.From(server, "Demo");
            var second = PackageProfile.From(server with { Service = "worker", Folder = "/opt/snet/worker", ListenUrl = "http://0.0.0.0:7010" }, "Worker");
            var bound = server with { PackageIds = [first.Id, second.Id] };
            await ServerEditorChecks.RunAsync(bound, [first, second], Require);
            var current = second.Bind(bound) with { LastDeployment = DeploymentOutcome.Failed, State = TargetState.Ready, LastDeploymentError = "install" };
            var unrelated = PackageProfile.From(server, "Other");
            var unchanged = MainWindowModel.RebindPackages([current], [first, second, unrelated], [first, second, unrelated with { Name = "Renamed" }]).Single();
            Require(ReferenceEquals(unchanged, current) && unchanged.ActivePackageId == second.Id, "unrelated edit keeps exact server and active package");
            var changed = MainWindowModel.RebindPackages([current], [first, second], [first, second with { Name = "Renamed" }]).Single();
            Require(changed.SessionId == current.SessionId && changed.ActivePackageId == second.Id &&
                changed.Service == second.Settings.Service && changed.PackageIds.SequenceEqual(bound.PackageIds) &&
                changed.LastDeploymentError == "install", "linked edit preserves active service, deployment order and result");
            var other = server with { SessionId = Guid.NewGuid(), Project = "All projects", State = TargetState.Failed };
            var scopes = ProjectScope.Create([other, current with { Project = "全部项目" }]);
            Require(scopes.Length == 3 && scopes.Select(scope => scope.Label).Distinct().Count() == 3 &&
                scopes.Count(scope => scope.Key == "") == 1, "project named like all-projects cannot expand scope");
            var queue = new DeploymentReservations();
            Require(DeploymentReservations.SelectTargets([current, other], true).Single() == current &&
                DeploymentReservations.SelectTargets([current, other], false).Length == 2, "retry ignores diagnostics and includes failed deployments only");
            Target[] group = [current, other];
            Require(queue.Reserve(group, item => item == other, default) == other && queue.Count == 0, "busy host blocks batch before any reservation");
            Require(queue.Reserve(group, _ => false, default) == null && queue.Contains(changed) &&
                queue.Reserve([changed], _ => false, default) == changed, "batch blocks duplicates despite record replacement");
            queue.Cancel(other);
            Require(!queue.Token(current).IsCancellationRequested && queue.Token(other).IsCancellationRequested, "cancel only selected reservation");
            queue.CancelAll();
            Require(queue.Token(current).IsCancellationRequested, "stop all cancels pending single reservations");
            queue.Release(group);
            Require(queue.Count == 0, "all reservations released");
            Require(!SourceInfo.IsLocalPath("//server/share/app.zip") && !SourceInfo.IsLocalPath(@"/\server/share/app.zip"), "reject mixed UNC paths before file access");
            var diagnostic = await Package.ReadDiagnosticsAsync(new StringReader("error NU1605: Sample\n" + new string('x', 2_000_000) + "tail"));
            Require(diagnostic.Length < 24000 && diagnostic.StartsWith("error NU1605") && diagnostic.EndsWith("tail"), "bounded publish diagnostics preserve early error and output tail");
            var portable = Config.ExportWorkspace(new([first, second], [bound]));
            Require(!portable.Contains("secret-") && first.Settings.Secret == "", "portable packages omit credentials");
            var imported = Config.ParseWorkspace(portable);
            Require(imported.Servers.Single().PackageIds.Length == 2 && PackageCatalog.Resolve(imported.Servers.Single(), imported.Packages)[1].Name == "Worker" && imported.Packages[0].Id != first.Id, "multi-package import remaps identities");
            Require(Config.FileName == Path.Combine(AppContext.BaseDirectory, "config", "servers.json"), "configuration follows executable");
            var legacyPath = Path.Combine(root.FullName, "old", "servers.json");
            var destination = Path.Combine(root.FullName, "app", "config", "servers.json");
            Require(Config.LoadOrMigrate(destination, legacyPath).Servers.Count == 0, "clean install");
            Config.SaveWorkspace(legacyPath, [bound], [first, second]);
            File.Copy(legacyPath, legacyPath + ".bak");
            var original = File.ReadAllBytes(legacyPath);
            var moved = Config.LoadOrMigrate(destination, legacyPath);
            Require(moved.Servers.Single().Secret == server.Secret && moved.Packages.Count == 2 &&
                File.ReadAllBytes(destination).SequenceEqual(original) && File.ReadAllBytes(destination + ".bak").SequenceEqual(original),
                "copy workspace and backup without re-encrypting");
            Config.SaveWorkspace(destination, [], []);
            Require(Config.LoadOrMigrate(destination, legacyPath).Servers.Count == 0 &&
                File.ReadAllBytes(legacyPath).SequenceEqual(original) && File.ReadAllBytes(destination + ".bak").SequenceEqual(original),
                "local configuration takes precedence and preserves backup");
            File.Delete(destination);
            Reject(() => Config.LoadOrMigrate(destination, legacyPath), "missing main file with backup blocks stale migration");
            File.Delete(destination + ".bak");
            File.WriteAllText(legacyPath, "{");
            Reject(() => Config.LoadOrMigrate(destination, legacyPath), "corrupt migration rejected");
            Require(!Directory.EnumerateFiles(Path.GetDirectoryName(destination)!).Any(), "no partial configuration after migration error");
            var restoredWorkspace = Config.DeserializeWorkspace(System.Text.Json.JsonSerializer.Serialize(new LocalWorkspace([first, second], [Config.Protect(bound)])));
            Require(restoredWorkspace.Servers[0].Secret == server.Secret && restoredWorkspace.Servers[0].PackageIds.SequenceEqual(bound.PackageIds), "local encrypted workspace round trip");
            var migrated = Config.DeserializeWorkspace(System.Text.Json.JsonSerializer.Serialize(new[] { Config.Protect(server) }));
            Require(migrated.Packages.Single().Id == migrated.Servers.Single().PackageIds.Single(), "legacy workspace migration");
            Reject(() => PackageCatalog.Materialize([bound], [first, second with { Settings = second.Settings with { ListenUrl = "http://0.0.0.0:7000" } }]), "wildcard port collision");
            Reject(() => PackageCatalog.Materialize([bound], [first, second with { Settings = second.Settings with { Folder = first.Settings.Folder } }]), "shared package directory");
            Reject(() => PackageCatalog.Materialize([bound], [first]), "missing assigned package");
            Reject(() => PackageCatalog.Materialize([server], [first]), "empty assignment");
            var env = ServiceUnit.ApplyEnvironment(server, "Environment=\"NO_PROXY=localhost,127.0.0.1\"\r\nASPNETCORE_URLS=http://0.0.0.0:7000");
            env.Validate();
            var multiple = env with { ListenUrl = "http://127.0.0.1:7000;http://0.0.0.0:7001" };
            multiple.Validate();
            Require(ServiceUnit.Parse(ServiceUnit.Format(multiple), multiple).ListenUrl == multiple.ListenUrl, "multiple listen addresses");
            Reject((env with { ListenUrl = "http://0.0.0.0:7000;bad" }).Validate, "invalid secondary URL");
            Require(env.EnvironmentLines == "NO_PROXY=localhost,127.0.0.1" && env.ListenUrl == "http://0.0.0.0:7000"
                && ServiceUnit.Format(env).Split("ASPNETCORE_URLS=").Length == 2, "mixed environment input generates one URL");
            Reject(() => ServiceUnit.ApplyEnvironment(server, "A=b\nEnvironment=\"A=c\""), "duplicate environment variable");
            Require(new RuntimeCheck(true, false, true, true).Missing(11, false) == ""
                && new RuntimeCheck(true, false, true, true).Missing(11, true) == "dotnet-sdk-11.0"
                && new RuntimeCheck(false, false, false, false).Missing(11, true) == "dotnet-sdk-11.0 python3 util-linux", "missing package selection");
            var legacy = System.Text.Json.JsonSerializer.Deserialize<Target>("{}")!;
            Require(legacy.RestartPolicy == "on-failure" && legacy.PreserveProduction, "legacy policy defaults");
            var local = Config.Protect(server);
            var encoded = System.Text.Json.JsonSerializer.Serialize(local);
            var restored = Config.Restore(System.Text.Json.JsonSerializer.Deserialize<LocalTarget>(encoded)!);
            Require(!encoded.Contains("secret-value") && !encoded.Contains("secret-admin") && local.Credentials.Length > 0
                && restored.Secret == server.Secret && restored.SudoPassword == server.SudoPassword && restored.Key == server.Key,
                "DPAPI private key passphrase and sudo round trip");
            var verified = server with { SshVerified = true };
            Require(first.Bind(verified).SshVerified && !Config.Restore(System.Text.Json.JsonSerializer.Deserialize<LocalTarget>(
                System.Text.Json.JsonSerializer.Serialize(Config.Protect(verified)))!).SshVerified, "verification is session-only");
            // 本机模拟 SSH 服务器在发送标识之前断开，不接触任何配置中的主机。
            using (var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0))
            using (var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10)))
            {
                listener.Start();
                var offline = verified with { Key = "", Port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port };
                using var session = new Remote(offline);
                var open = session.OpenShellAsync(deadline.Token);
                using (var socket = await listener.AcceptTcpClientAsync(deadline.Token))
                    socket.Close();
                bool rejected = false;
                try { await open; }
                catch (Exception error) when (error is Renci.SshNet.Common.SshConnectionException or IOException or System.Net.Sockets.SocketException)
                {
                    rejected = true;
                }
                Require(rejected && !session.IsConnected, "SSH handshake closed before monitoring");
                try
                {
                    await session.OpenShellAsync(new CancellationToken(true));
                    throw new Exception("Cancelled connection accepted");
                }
                catch (OperationCanceledException)
                {
                    Require(!listener.Pending(), "cancelled monitoring opens no connection");
                }
            }
            var password = server with { Key = "" };
            Require(Config.Restore(Config.Protect(password)).Secret == password.Secret, "SSH password round trip");
            Reject(() => Config.Restore(local with { KeyPath = "changed" }), "credential identity mismatch");
            Require(Config.Protect(server with { Secret = "", SudoPassword = "" }).Credentials == "", "clear credentials");
            foreach (var policy in new[] { "no", "always", "on-failure" })
            {
                var policyTarget = ServiceUnit.Parse(ServiceUnit.Format(server).Replace("Restart=on-failure", "Restart=" + policy), server);
                Require(policyTarget.RestartPolicy == policy && ServiceUnit.Format(policyTarget).Contains("Restart=" + policy), "restart " + policy);
            }
            var unit = ServiceUnit.Format(server).Replace("Description=snet-monitor", "Description=Snet Visual Monitoring Platform")
                .Replace("RestartSec=5", "RestartSec=9").Replace("User=deploy", "User=ys")
                .Replace("Environment=", "Environment=\"NO_PROXY=localhost,127.0.0.1,github.com\"\nEnvironment=")
                .Replace("/opt/snet/monitor/current", "/home/ys/test");
            var parsed = ServiceUnit.Parse(unit, server);
            Require(parsed.UnitDescription == "Snet Visual Monitoring Platform" && parsed.RestartSeconds == 9 &&
                parsed.EnvironmentLines.StartsWith("NO_PROXY=") && parsed.ListenUrl == server.ListenUrl &&
                parsed.Entry == server.Entry && parsed.User == server.User && parsed.Folder == server.Folder, "whole unit adapts to target");
            Reject(() => ServiceUnit.Parse(unit + "\nExecStartPre=unsafe", server), "unknown directive");
            Reject(() => ServiceUnit.Parse(unit.Replace("RestartSec=9", "RestartSec=-1"), server), "invalid delay");
            Reject(() => ServiceUnit.Parse(unit.Replace("NO_PROXY=", "TOKEN="), server), "secret environment variable");
            var json = Config.Export([server]);
            var copy = Config.Parse(json).Single();
            Require(copy.StartCommand == "/usr/share/dotnet/dotnet /opt/snet/monitor/current/Demo.dll --environment Production" && copy.ListenUrl == server.ListenUrl, "startup round trip");
            foreach (int badPort in new[] { 0, 65536, 99999 })
                Reject((copy with { HealthUrl = $"http://127.0.0.1:{badPort}/health" }).Validate, "invalid health port " + badPort);
            (copy with { HealthUrl = "https://localhost:65535/" }).Validate();
            var frame = Sample.Parse("20 30 64\n1024 2048\n0, GPU-test, A, 25, 512, 1024, 62");
            var renumbered = Sample.Parse("20 30 64\n1024 2048\n1, GPU-test, A, 25, 512, 1024, 62");
            Require(frame.Gpus[0].Identity == renumbered.Gpus[0].Identity && frame.Gpus[0].Name == "GPU 0 · A", "stable GPU identity when index changes");
            Reject((copy with
            {
                ListenUrl = "http://localhost:65536"
            }).Validate, "invalid listen port");
            Reject((copy with
            {
                EnvironmentLines = "TEST=ok\n[Service]"
            }).Validate, "unit injection");
            Reject((copy with
            {
                Arguments = "--name \"; reboot"
            }).Validate, "shell injection");
            Reject((copy with
            {
                ReleaseVersion = "../wrong"
            }).Validate, "version traversal");
            Require(!json.Contains("secret-") && !copy.Approved && copy.Pin == "" && copy.Net == 11, "export excludes credentials, approval and trust");
            Reject(() => Config.Parse("[]"), "empty import");
            Reject(server.CheckSource, "missing source");
            Reject((server with
            {
                Service = "demo;shutdown"
            }).Validate, "invalid service");
            Reject((server with
            {
                Folder = "/opt/../etc"
            }).Validate, "path traversal");
            Reject((server with
            {
                HealthUrl = "http://example.com"
            }).Validate, "non-local health URL");
            Require(server.Overlaps(server with
            {
                Service = "test",
                Folder = server.Folder + "/nested"
            }), "overlapping destinations");
            Require(!server.Overlaps(server with
            {
                Host = "localhost"
            }), "distinct addresses");
            var sample = Sample.Parse("20 50 64\n100 500\n0, NVIDIA A, 60, 1024, 2048, 54\n1, NVIDIA B, N/A, 100, 2048, 39");
            Require(sample.Gpus.Count == 2 && sample.Gpus[0].Used == 1 && sample.Gpus[1].Load == null, "dual GPU / unavailable");
            var missingMemory = Sample.Parse("12 30 16\n100 500\n0, NVIDIA A, 72, N/A, N/A, N/A");
            Require(missingMemory.Gpus.Single().Load == 72 && double.IsNaN(missingMemory.Gpus[0].Used) &&
                missingMemory.GpuIssue == "partial", "GPU load survives missing VRAM");
            var snapshot = HostSnapshot.Parse("node-1\nUbuntu 24.04\n6.8.0\nx86_64\nAMD EPYC\n8\n16\n91234\n12 30 16\n100 500\n0, GPU A, 72, 1024, 4096, 45\n1, GPU B, N/A, N/A, N/A, N/A");
            Require(snapshot.Processor == "AMD EPYC" && snapshot.Cores == 8 && snapshot.Threads == 16 && snapshot.Uptime?.TotalSeconds == 91234 &&
                snapshot.Reading.Gpus.Count == 2 && snapshot.Reading.Gpus[0].Total == 4, "system snapshot with multiple GPUs");
            var cpuOnly = HostSnapshot.Parse("node-2\nUbuntu\n6.8\narm64\n-\n-\n4\n-\n8 35 32\n100 500\ngpu-error:missing");
            Require(cpuOnly.Cores == null && cpuOnly.Uptime == null && cpuOnly.Reading.Gpus.Count == 0 && cpuOnly.Reading.Ram == 35,
                "snapshot without GPU or core metadata");
            Reject(() => HostSnapshot.Parse("node-3\nUbuntu"), "incomplete snapshot");
            Require(!System.Text.Json.JsonSerializer.Serialize(server with { Snapshot = snapshot }).Contains("node-1"), "snapshot excluded from workspace");
            var gpuTimeout = Sample.Parse("12 30 16\n100 500\ngpu-error:124");
            Require(gpuTimeout.GpuIssue == "124" && gpuTimeout.Cpu == 12 && gpuTimeout.Gpus.Count == 0, "GPU timeout keeps CPU sample");
            Require(Sample.Parse("12 30 16\n100 500\n0, GPU, A, N/A, 1024, 2048, N/A").Gpus.Single().Used == 1,
                "GPU name containing comma and missing load");
            Require(Sample.Parse("12 30 16\n100 500").Gpus.Count == 0, "CPU only");
            File.WriteAllText(file, "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net11.0</TargetFramework><OutputType>Exe</OutputType><NuGetAudit>false</NuGetAudit></PropertyGroup></Project>");
            File.WriteAllText(Path.Combine(root.FullName, "Program.cs"), "System.Console.WriteLine(123);");
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
            var ct = timeout.Token;
            var zip = await Package.BuildAsync(server, Path.Combine(root.FullName, "obj", "sample"), ct);
            Require(File.Exists(zip), "local linux-x64 publish and ZIP");
            Require(SourceInfo.Detect(file) == ("Demo.dll", 11) && SourceInfo.Detect(zip) == ("Demo.dll", 11)
                && !SourceInfo.RequiresWeb(zip, "Demo.dll"), "automatic project and ZIP metadata");
            File.WriteAllText(Path.Combine(root.FullName, "Multi.csproj"), "<Project><PropertyGroup><TargetFrameworks>net10.0;net11.0</TargetFrameworks></PropertyGroup></Project>");
            Reject(() => SourceInfo.Detect(Path.Combine(root.FullName, "Multi.csproj")), "ambiguous framework requires input");
            var zipTarget = server with
            {
                Source = zip
            };
            zipTarget.CheckSource();
            var cancelledWork = Path.Combine(root.FullName, "cancelled");
            try
            {
                await Package.BuildAsync(zipTarget, cancelledWork, new CancellationToken(true));
                throw new Exception("Cancelled ZIP accepted");
            }
            catch (OperationCanceledException) { Require(!Directory.Exists(cancelledWork), "cancelled ZIP creates no output"); }
            var copied = await Package.BuildAsync(zipTarget, Path.Combine(root.FullName, "copy"), ct);
            await BuildCacheChecks.RunAsync(zipTarget);
            Require(File.ReadAllBytes(copied).SequenceEqual(File.ReadAllBytes(zip)), "async ZIP copy is byte-identical");
            using (var webZip = ZipFile.Open(copied, ZipArchiveMode.Update))
            {
                webZip.GetEntry("Demo.runtimeconfig.json")!.Delete();
                using var writer = new StreamWriter(webZip.CreateEntry("Demo.runtimeconfig.json").Open());
                writer.Write("""{"runtimeOptions":{"tfm":"net11.0","frameworks":[{"name":"Microsoft.AspNetCore.App"}]}}""");
            }
            Require(SourceInfo.CheckPrerequisites(zipTarget with { Source = copied }), "preflight detects ASP.NET Core in ZIP before upload");
            Reject((zipTarget with
            {
                Net = 10
            }).CheckSource, "framework mismatch");
            Reject((zipTarget with
            {
                Entry = "Wrong.dll"
            }).CheckSource, "wrong DLL");
            // 用隔离项目模拟降级诊断，确保后续长输出不会挤掉版本和依赖链。
            var failure = """
                <Target Name="SimulateDowngrade" BeforeTargets="PrepareForBuild">
                    <Error Code="NU1605" Text="检测到包降级 Sample.Core 2.0.0 -&gt; 1.0.0" ContinueOnError="ErrorAndContinue" />
                    <Error Code="NU1605" Text="Demo -&gt; Dependency -&gt; Sample.Core (&gt;= 2.0.0)" ContinueOnError="ErrorAndContinue" />
                    <Error Code="NU1605" Text="Demo -&gt; Sample.Core (&gt;= 1.0.0)" ContinueOnError="ErrorAndContinue" />
                    <Message Importance="high" Text="PADDING" />
                </Target>
                """.Replace("PADDING", new string('x', 1500));
            File.WriteAllText(file, File.ReadAllText(file).Replace("</Project>", failure + "</Project>"));
            try
            {
                await Package.BuildAsync(server, Path.Combine(root.FullName, "obj", "failed"), ct);
                throw new Exception("Expected publish failure");
            }
            catch (Exception ex) when (ex.Message.Contains("NU1605"))
            {
                Require(ex.Message.Contains("检测到包降级 Sample.Core 2.0.0 -> 1.0.0")
                    && ex.Message.Contains("Demo -> Dependency -> Sample.Core")
                    && ex.Message.Contains("Demo -> Sample.Core")
                    && !ex.Message.Contains(new string('x', 100)), "UTF-8 diagnostics and dependency chains");
            }
            if (args.Length == 1)
            {
                var fixture = copy with
                {
                    Port = int.Parse(args[0]),
                    Secret = "fixture"
                };
                using (var probe = new Remote(fixture))
                    fixture.Pin = await probe.ProbeAsync(ct);
                Require(fixture.Pin.Length > 20, "SSH probe");
                using var remote = new Remote(fixture);
                Require(await remote.RunAsync("uname -sm", ct) == "Linux x86_64", "pinned SSH");
                Require((await remote.UploadAsync(zip, Console.WriteLine, ct)).Contains("fixture-ok"), "SFTP ZIP and simulated service");
                using var bad = new Remote(fixture with
                {
                    Pin = "mismatch"
                });
                try
                {
                    await bad.RunAsync("uname -sm", ct);
                    throw new Exception("wrong host accepted");
                }
                catch (InvalidOperationException) { Console.WriteLine("OK changed fingerprint rejected"); }
            }
            using (var archive = ZipFile.Open(zip, ZipArchiveMode.Update))
                archive.CreateEntry("../outside");
            Reject(zipTarget.CheckSource, "unsafe ZIP entry");
        }
        finally { root.Delete(true); }
    }
}
