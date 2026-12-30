using Snet.Deploy;

/// <summary>离线核对按服务器与包标识继承、覆盖、重绑以及发布时的有效配置。</summary>
internal static class PackageOverrideChecks
{
    /// <summary>组合两台主机和两个包，验证默认值、显式值、服务切换及恢复默认互不污染。</summary>
    /// <param name="root">测试进程独占的临时目录。</param>
    /// <param name="check">验证成功路径及不可变性。</param>
    /// <param name="reject">验证配置错误在保存或部署前被拒绝。</param>
    /// <returns>进入发布预检回调后主动取消的离线验证任务。</returns>
    public static async Task RunAsync(string root, Action<bool, string> check, Action<Action, string> reject)
    {
        var app = PackageProfile.From(new Target
        {
            Source = Path.Combine(root, "Override.csproj"), Entry = "Override.dll",
            ListenUrl = "https://127.0.0.1:7000;http://localhost:7070", HealthUrl = "https://localhost:7000/health",
            Arguments = "--gpu 0", EnvironmentLines = "MODE=default", AlwaysRestart = true
        }, "Monitor");
        var worker = PackageProfile.From(new Target
        {
            Source = app.Settings.Source, Entry = app.Settings.Entry, Service = "worker",
            Folder = "/opt/worker", ListenUrl = "http://0.0.0.0:8080"
        }, "Worker");
        PackageProfile[] packages = [app, worker];
        var shared = new Target { Name = "A", Project = "Test", Host = "localhost", PackageIds = [app.Id, worker.Id] };
        var custom = new PackageOverride
        {
            ListenPort = 9000, Folder = "/srv/line2", Service = "monitor-2",
            Arguments = "--gpu 1", EnvironmentLines = "MODE=local\nCUDA_VISIBLE_DEVICES=1",
            Enable = false, RestartOnFailure = false
        };
        var specific = shared with
        {
            Name = "B", Host = "127.0.0.1", SessionId = Guid.NewGuid(), Pin = "offline",
            PackageOverrides = shared.PackageOverrides.Add(app.Id, custom)
        };
        var targets = PackageCatalog.Materialize([shared, specific], packages);
        var current = targets[1];
        check(targets[0].ListenUrl == app.Settings.ListenUrl && targets[0].Enable && targets[0].RestartPolicy == "always" &&
            targets[0].PackageOverrides.Count == 0 && app.Settings.Service == "snet-monitor" && app.Settings.Arguments == "--gpu 0",
            "One server override leaves the shared profile and the other server unchanged");
        check(current.ListenUrl == "https://127.0.0.1:9000;http://localhost:7070" &&
            current.HealthUrl == "https://localhost:9000/health" && !current.Enable && current.RestartPolicy == "no" &&
            current.Unit == "monitor-2.service" && current.ActivePackageId == app.Id && current.Pin == specific.Pin,
            "Overrides retain the protocol, secondary listener, login and explicit false values");
        var unit = ServiceUnit.Format(current);
        await using var remote = new Remote(current);
        string variables = remote.DeploymentVariables("deploy", Guid.NewGuid().ToString("N"), false, "1.0.0");
        check(variables.Contains("listen='" + current.ListenUrl + "'") && variables.Contains("health='" + current.HealthUrl + "'") &&
            variables.Contains("enable=disable\n") && variables.Contains("restart=no\n") && variables.Contains("args='--gpu 1'") &&
            variables.Contains("environment='MODE=local\nCUDA_VISIBLE_DEVICES=1'") && variables.Contains("'/srv/line2'") &&
            variables.Contains("'monitor-2'"), "Deployment script receives the effective service, directory, health check and startup options");
        check(unit.Contains("WorkingDirectory=/srv/line2/current") &&
            unit.Contains("ExecStart=dotnet /srv/line2/current/Override.dll --gpu 1") &&
            unit.Contains("ASPNETCORE_URLS=" + current.ListenUrl) && unit.Contains("Restart=no") &&
            unit.Contains("CUDA_VISIBLE_DEVICES=1") && unit.Contains("MODE=local") && !unit.Contains("MODE=default"),
            "Generated systemd unit uses only the effective folder, listener, arguments, environment and restart policy");
        var alternate = worker.Bind(current);
        check(alternate.Service == "worker" && alternate.ListenUrl == worker.Settings.ListenUrl &&
            alternate.Enable && app.Bind(alternate).Service == current.Service &&
            app.Bind(alternate).PackageIds.SequenceEqual(specific.PackageIds),
            "Switching services keeps overrides by package id without affecting another package or deployment order");

        var changed = app with
        {
            Settings = app.Settings with
            {
                ListenUrl = "http://0.0.0.0:7100", HealthUrl = "http://localhost:7101/health",
                Folder = "/srv/shared", Arguments = "--gpu 3", ReleaseVersion = "2.0"
            }
        };
        var updated = MainWindowModel.RebindPackages(targets, [.. packages], [changed, worker]);
        check(updated[0].Folder == "/srv/shared" && updated[0].ListenUrl == "http://0.0.0.0:7100" &&
            updated[1].ListenUrl == "http://0.0.0.0:9000" && updated[1].HealthUrl == changed.Settings.HealthUrl &&
            updated[1].Arguments == custom.Arguments && updated[1].Folder == custom.Folder && updated[1].ReleaseVersion == "2.0",
            "Shared edits refresh inherited fields, preserve explicit fields and leave an independent health port alone");
        var reset = changed.Bind(updated[1] with { PackageOverrides = updated[1].PackageOverrides.Remove(app.Id) });
        check(reset.Folder == "/srv/shared" && reset.Arguments == "--gpu 3" && reset.ListenUrl == changed.Settings.ListenUrl &&
            reset.RestartPolicy == "always" && reset.Enable && updated[1].PackageOverrides.Count == 1,
            "Reset restores the latest defaults and does not mutate an earlier server snapshot");
        CheckFields(app.Settings, check, reject);
        CheckConflicts(specific, app, worker, reject);
        await CheckEditorAsync(current, packages, check);
        await CheckRolloutAsync(specific, packages, check);
    }

    /// <summary>重开服务器草稿后测试恢复、解绑、复制和取消，不访问真实磁盘配置或主机。</summary>
    /// <param name="server">首个包有专属配置的原主机。</param>
    /// <param name="packages">共享目录。</param>
    /// <param name="check">记录各编辑路径的验证结果。</param>
    /// <returns>执行临时保存回调的任务。</returns>
    static async Task CheckEditorAsync(Target server, PackageProfile[] packages, Action<bool, string> check)
    {
        Target? saved = null;
        var editor = new ServerEditorViewModel(server, false, packages,
            target => { saved = target; return Task.CompletedTask; }, () => null);
        var choice = editor.Choices[0];
        var dialog = new PackageOverrideEditorViewModel(choice, server.Name, value => choice.Override = value);
        check(dialog.ListenPort.IsCustom && dialog.ListenPort.Value == "9000" && !dialog.ListenHost.IsCustom &&
            dialog.Enable.IsCustom && !dialog.Enable.Value, "Reopening a server separates explicit false from inherited values");
        dialog.ResetCommand.Execute(null);
        await dialog.SaveCommand.ExecuteAsync(null);
        check(saved == null && !choice.HasOverride && server.PackageOverrides.Count == 1 && server.Service == "monitor-2",
            "Applying defaults changes only the draft until the outer server editor saves");
        await editor.SaveCommand.ExecuteAsync(null);
        check(saved?.PackageOverrides.Count == 0 && saved.Service == packages[0].Settings.Service &&
            saved.ListenUrl == packages[0].Settings.ListenUrl && saved.Enable, "Saving a reset removes the override and restores inherited fields");
        saved = null;
        var copy = new ServerEditorViewModel(server, true, packages,
            target => { saved = target; return Task.CompletedTask; }, () => null);
        copy.Choices[0].Selected = false;
        await copy.SaveCommand.ExecuteAsync(null);
        check(saved?.PackageOverrides.Count == 0 && saved.PackageIds.SequenceEqual([packages[1].Id]) &&
            saved.Pin == "" && !saved.SshVerified && server.PackageOverrides.Count == 1,
            "Unlinking in a copy drops the override and never changes the original or copies SSH trust");
    }

    /// <summary>验证空字符串与继承的区别、独立监听分量、健康检查显式优先和缺省监听处理。</summary>
    /// <param name="settings">具有多个监听端点的共享配置。</param>
    /// <param name="check">验证有效配置。</param>
    /// <param name="reject">验证不完整的监听设置。</param>
    static void CheckFields(Target settings, Action<bool, string> check, Action<Action, string> reject)
    {
        var clear = new PackageOverride { EnvironmentLines = "", Arguments = "", HealthUrl = "" };
        var result = clear.Apply(settings);
        check(new PackageOverride().IsEmpty && !clear.IsEmpty && !new PackageOverride { Enable = false }.IsEmpty &&
            result.EnvironmentLines == "" && result.Arguments == "" && result.HealthUrl == "" && result.ListenUrl == settings.ListenUrl,
            "Explicit empty values clear inherited text and false is a real setting");
        var host = new PackageOverride { ListenHost = "0.0.0.0" };
        check(host.Apply(settings).ListenUrl == "https://0.0.0.0:7000;http://localhost:7070",
            "Host-only override preserves the inherited port");
        var port = new PackageOverride { ListenPort = 9443, HealthUrl = "http://localhost:7000/custom" };
        check(port.Apply(settings).HealthUrl == port.HealthUrl, "Explicit health URL wins over listener port adjustment");
        var unbound = settings with { ListenUrl = "", HealthUrl = "" };
        reject(() => host.Apply(unbound), "Adding a listener requires a port");
        reject(() => port.Apply(unbound), "Adding a listener requires a host");
        check((host with { ListenPort = 65535 }).Apply(unbound).ListenUrl == "http://0.0.0.0:65535",
            "A complete server override can add an HTTP listener to a package without one");
    }

    /// <summary>验证绑定后的目录、服务名、监听冲突和无效覆盖在目标登记阶段即被拦截。</summary>
    /// <param name="server">已绑定两个部署包的测试服务器。</param>
    /// <param name="app">允许覆盖的主服务。</param>
    /// <param name="worker">提供冲突条件的同机服务。</param>
    /// <param name="reject">验证非法输入。</param>
    static void CheckConflicts(Target server, PackageProfile app, PackageProfile worker, Action<Action, string> reject)
    {
        void Invalid(PackageOverride value, string reason) => reject(() => PackageCatalog.Materialize(
            [server with { PackageOverrides = server.PackageOverrides.SetItem(app.Id, value) }], [app, worker]), reason);
        Invalid(new() { Service = worker.Settings.Service }, "Override cannot reuse a sibling service");
        Invalid(new() { Folder = worker.Settings.Folder + "/child" }, "Override cannot nest directories across packages");
        Invalid(new() { ListenPort = 8080 }, "Wildcard listener blocks a conflicting override on the same machine");
        Invalid(new() { ListenPort = 7070 }, "Override cannot collide with a secondary listener");
        Invalid(new() { ListenHost = "0.0.0.0", ListenPort = 7070 }, "Wildcard override cannot mask the secondary listener");
        Invalid(new() { ListenPort = 0 }, "Override rejects port zero");
        Invalid(new() { ListenPort = 65536 }, "Override rejects out-of-range ports");
        Invalid(new() { ListenHost = "localhost:9000/path" }, "Host override cannot embed a port or path");
        Invalid(new() { EnvironmentLines = "MODE=1\nMODE=2" }, "Duplicate environment keys are not ambiguous");
        Invalid(new() { EnvironmentLines = "ASPNETCORE_URLS=http://localhost:5000" }, "Environment cannot bypass listener validation");
        Invalid(new() { Folder = "/tmp/invalid" }, "Override enforces the allowed deployment roots");
        Invalid(new() { Arguments = "--gpu 1\n--extra" }, "Override rejects multiline arguments");
        Invalid(new() { HealthUrl = "http://example.org:8080/" }, "Override keeps health checks local");
        reject(() => PackageCatalog.Materialize([server with { PackageIds = [worker.Id] }], [app, worker]),
            "An override for an unlinked package cannot silently become active later");
    }

    /// <summary>从真实发布入口读取生效目标，在运行时检查回调中中止，不构建、连接或上传。</summary>
    /// <param name="server">有专属配置的离线服务器。</param>
    /// <param name="packages">本次发布的共享包目录。</param>
    /// <param name="check">验证传入发布回调的配置。</param>
    /// <returns>本地预检与主动取消的验证任务。</returns>
    static async Task CheckRolloutAsync(Target server, PackageProfile[] packages, Action<bool, string> check)
    {
        await File.WriteAllTextAsync(packages[0].Settings.Source, "<Project Sdk=\"Microsoft.NET.Sdk.Web\"/>");
        using var stop = new CancellationTokenSource();
        Target? observed = null;
        try
        {
            await PackageRollout.RunAsync(server, packages, (target, _, _, token) =>
            {
                observed = target;
                stop.Cancel();
                return Task.FromCanceled(token);
            }, _ => throw new InvalidOperationException("Unexpected build"), (_, _) => { }, _ => { }, stop.Token);
            throw new InvalidOperationException("Expected cancellation before SSH");
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            check(observed?.Service == "monitor-2" && observed.Folder == "/srv/line2" && !observed.Enable &&
                observed.ListenUrl == "https://127.0.0.1:9000;http://localhost:7070",
                "Deployment runtime preflight receives the effective target before any SSH access");
        }
    }
}
