using System.Net;
using System.Net.Http;

namespace Snet.Deploy;

/// <summary>验证只读诊断的请求范围、权限提示、失败判定和单机窗口，不访问外部主机。</summary>
internal static class ServiceDiagnosticChecks
{
    const string running = "MainPID=42\nActiveState=active\nNRestarts=0\nHTTP 200\nunsafe-output";
    const string ready = "runtime=ok\naccess=ok\ngpu=absent\nfree=1024\nport=owned";

    /// <summary>构造多包主机及专属端口，在内存通道验证完整的诊断分支。</summary>
    /// <param name="check">回归套件断言。</param>
    /// <returns>离线检查完成的任务。</returns>
    internal static async Task RunAsync(Action<bool, string> check)
    {
        var profile = PackageProfile.From(new Target
        {
            Source = "demo.zip", Entry = "demo.dll", UserService = true,
            ListenUrl = "http://0.0.0.0:7000;https://other.invalid:8443", HealthUrl = "http://127.0.0.1:7000/health"
        }, "Current package");
        var host = new Target
        {
            Name = "fixture", Host = "192.0.2.10", Project = "Site", Secret = "unsafe-credential", Pin = "fixture",
            SshVerified = true, Approved = true, PackageIds = [Guid.NewGuid(), profile.Id], ActivePackageId = profile.Id
        };
        host.PackageOverrides = host.PackageOverrides.Add(profile.Id, new() { ListenPort = 7100, Service = "custom" });
        var target = profile.Bind(host);
        var root = target with { HealthUrl = "" };
        check(ServiceDiagnostics.Loopback(root) == "http://127.0.0.1:7100/" &&
            ServiceDiagnostics.Loopback(root with { ListenUrl = "https://other.invalid:8443" }) == "" &&
            ServiceDiagnostics.ClientAddress(root with { ListenUrl = "https://other.invalid:8443" })?.AbsoluteUri == "https://192.0.2.10:8443/",
            "Only supported loopback addresses are probed locally and listener hostnames never override the verified SSH host");
        string preview = MaintenanceCommands.Describe(MaintenanceTask.Diagnostics, target, new MaintenanceOptions());
        check(preview.Contains("Ubuntu GET http://127.0.0.1:7100/health") && preview.Contains("Windows GET http://192.0.2.10:7100/"),
            "Diagnostic review identifies both configured destinations before dispatch");
        using var handler = new DiagnosticHttpHandler();
        using var http = new HttpClient(handler);
        var denied = await ServiceDiagnostics.EvaluateAsync(target, true, running, ready, http, default);
        check(!denied.Passed && denied.Text.Contains("HTTP 200") && denied.Text.Contains("Windows · HTTP 403") &&
            denied.Text.Contains(App.Translate("DiagnosticAccessPolicy")) && denied.Text.Contains("7100/health") &&
            !denied.Text.Contains("unsafe-") && handler.Addresses.Single().AbsoluteUri == "http://192.0.2.10:7100/",
            "Windows 403 is distinct from Ubuntu 200 and only the selected host and effective listener are requested");
        handler.Status = HttpStatusCode.OK;
        var ok = await ServiceDiagnostics.EvaluateAsync(target, true, running, ready, http, default);
        check(ok.Passed && ok.Text.Contains("custom.service") && ok.Text.Contains("1024 MiB") && ok.Text.Contains("GPU"),
            "Optional GPU is not required when all configured checks pass");
        var rejected = await ServiceDiagnostics.EvaluateAsync(target, false, running.Replace("200", "403"), ready, http, default);
        check(!rejected.Passed && rejected.Text.Contains("HTTP 403") && rejected.Text.Contains("Windows · HTTP 200"),
            "A healthy client request cannot override a rejected loopback check");
        handler.Status = HttpStatusCode.Redirect;
        var redirect = await ServiceDiagnostics.EvaluateAsync(target, true, running, ready, http, default);
        check(!redirect.Passed && redirect.Text.Contains("HTTP 302") && handler.Addresses.Count == 4,
            "A redirect is reported without a follow-up request");
        var other = await ServiceDiagnostics.EvaluateAsync(target, true, running, ready.Replace("owned", "other"), http, default);
        var stopped = await ServiceDiagnostics.EvaluateAsync(target, false, "ActiveState=failed\nMainPID=0", ready, http, default);
        var none = target with { ListenUrl = "", HealthUrl = "" };
        var skipped = await ServiceDiagnostics.EvaluateAsync(none, true, running, ready, http, default);
        check(!other.Passed && !stopped.Passed && stopped.Text.Contains("failed") && skipped.Passed && handler.Addresses.Count == 4,
            "Unowned, inactive and unconfigured listeners generate no client request");
        foreach (var missing in new[] { "runtime=ok", "access=ok", "free=1024" })
        {
            var unavailable = await ServiceDiagnostics.EvaluateAsync(none, true, running, ready.Replace(missing, ""), http, default);
            check(!unavailable.Passed, "Required environment check cannot be missing: " + missing);
        }
        await CheckGuardsAsync(target, http, handler, check);
        await CheckWindowAsync(host, profile, check);
    }

    /// <summary>验证未信任的主机、非法 URL、超时和显式取消不会被当成成功响应。</summary>
    /// <param name="target">当前有效包。</param>
    /// <param name="http">纯内存请求客户端。</param>
    /// <param name="handler">用于记录发送次数的模拟处理程序。</param>
    /// <param name="check">回归断言。</param>
    /// <returns>保护条件检查完成的任务。</returns>
    static async Task CheckGuardsAsync(Target target, HttpClient http, DiagnosticHttpHandler handler, Action<bool, string> check)
    {
        int before = handler.Addresses.Count;
        foreach (var invalid in new[] { target with { SshVerified = false }, target with { HealthUrl = "https://other.invalid/" },
            target with { Host = "host@other.invalid" }, target with { ListenUrl = "file:///tmp/local" } })
        {
            try
            {
                await ServiceDiagnostics.EvaluateAsync(invalid, true, running, ready, http, default);
                throw new Exception("Unexpected HTTP request");
            }
            catch (Exception error) when (error is InvalidDataException or InvalidOperationException)
            {
                check(handler.Addresses.Count == before, "Invalid diagnostic destination refused without dispatch");
            }
        }
        handler.Delay = _ => throw new TaskCanceledException();
        var timeout = await ServiceDiagnostics.EvaluateAsync(target, true, running, ready, http, default);
        check(!timeout.Passed && timeout.Text.Contains(App.Translate("DiagnosticNoResponse")), "HTTP timeout is not a cancellation or 403");
        using var cancel = new CancellationTokenSource();
        handler.Delay = token =>
        {
            cancel.Cancel();
            return Task.Delay(Timeout.Infinite, token);
        };
        try
        {
            await ServiceDiagnostics.EvaluateAsync(target, true, running, ready, http, cancel.Token);
            throw new Exception("Cancellation was swallowed");
        }
        catch (OperationCanceledException) { check(cancel.IsCancellationRequested, "Stop cancels an active HTTP request"); }
    }

    /// <summary>单机入口自动选择当前部署包。拒绝更换的包和多主机，保留取消、详情与脱敏导出能力。</summary>
    /// <param name="host">含多个包关联的服务器。</param>
    /// <param name="profile">当前包。</param>
    /// <param name="check">回归断言。</param>
    /// <returns>界面模型离线执行任务。</returns>
    static async Task CheckWindowAsync(Target host, PackageProfile profile, Action<bool, string> check)
    {
        int calls = 0;
        var engine = new MaintenanceEngine([host], [profile], [], true)
        {
            Simulation = (step, _) =>
            {
                calls++;
                return Task.FromResult(step.Target.Unit + " " + step.Target.Secret);
            }
        };
        var model = new MaintenanceWindowModel(engine);
        await model.LoadAsync();
        await model.DiagnoseCurrentAsync();
        check(calls == 1 && model.Capture().Tasks.SequenceEqual([MaintenanceTask.Diagnostics]) &&
            model.Package?.Id == profile.Id && model.HasSelection && model.CanExport && model.Detail.Contains("custom.service") &&
            !model.Detail.Contains(host.Secret), "Single-server diagnostics preserve current package overrides, detail and redacted export");
        host.ActivePackageId = host.PackageIds[0];
        await model.DiagnoseCurrentAsync();
        var multi = new MaintenanceWindowModel(new MaintenanceEngine([host, host with { SessionId = Guid.NewGuid() }], [profile], [], true));
        await multi.DiagnoseCurrentAsync();
        check(calls == 1 && multi.Results.Count == 0, "Single-server diagnostics refuse changed package or multiple hosts");
    }
}
