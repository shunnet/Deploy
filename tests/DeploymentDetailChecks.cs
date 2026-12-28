using System.Text.Json;
using Snet.Deploy;

/// <summary>离线验证逐包预检详情和版本记录，不访问真实服务器或切换全局语言。</summary>
internal static class DeploymentDetailChecks
{
    /// <summary>验证部署详情的显示状态、原始诊断、临时数据和版本协议。</summary>
    /// <param name="check">测试宿主提供的断言及报告委托。</param>
    /// <param name="reject">确认异常协议输入受到拒绝的断言。</param>
    internal static void Run(Action<bool, string> check, Action<Action, string> reject)
    {
        CheckPreflight(check);
        CheckReleases(check, reject);
    }

    /// <summary>验证同时存在成功和失败的多个部署包，保证错误内容及归属不变。</summary>
    /// <param name="check">测试宿主提供的断言及报告委托。</param>
    static void CheckPreflight(Action<bool, string> check)
    {
        const string success = "架构、运行时、服务名和目录检查通过 / Architecture, runtime, unit and directory checked";
        const string error = "Permission denied / 拒绝访问\r\n\r\n/opt/snet/team A/current/Gateway.dll";
        var project = new PreflightResult("Monitor", "monitor.service", false, true, ".NET 11.0", success);
        var archive = new PreflightResult("Gateway", "gateway.service", true, true, ".NET 11.0", Error: error);
        check(project.Passed && !project.Failed && !project.IsPreview &&
            project.RemoteText == Language.Translate("架构、运行时、服务名和目录检查通过", "Architecture, runtime, unit and directory checked"),
            "Successful preflight shows the standard remote result in the current language only");
        check(!archive.Passed && archive.Failed && !archive.IsPreview && archive.Report.EndsWith(error, StringComparison.Ordinal) &&
            !archive.Report.Contains("monitor.service"), "Remote failure preserves multiline diagnostics and paths within one package");
        var local = archive with { SourceChecked = false, Runtime = "", Error = "Missing /tmp/Gateway.zip" };
        check(local.Failed && !local.Passed && !local.IsPreview && local.SourceText == Language.Translate("ZIP 压缩包", "ZIP archive"),
            "Local failure never claims the source was verified");
        var preview = project with { SourceChecked = false, RemoteResult = null };
        check(preview.IsPreview && !preview.Passed && !preview.Failed && preview.RemoteText.Length == 0 &&
            preview.Status == Language.Translate("离线预览", "Offline preview"), "Offline previews do not claim actual checks");
        const string custom = "OK /opt/snet/Monitor\n/var/lib/monitor";
        check((project with { RemoteResult = custom }).RemoteText == custom, "Custom remote output keeps paths and line breaks");

        var server = new Target { CheckResults = [project, archive] };
        var profile = PackageProfile.From(server with { Service = "gateway" }, archive.Name);
        var bound = profile.Bind(server);
        check(server.Report == project.Report + "\n\n" + archive.Report && bound.Report == server.Report &&
            bound.CheckResults.SequenceEqual(server.CheckResults) && profile.Settings.CheckResults.Count == 0,
            "Rebinding a package keeps the server's ordered results without adding them to package settings");
        var json = JsonSerializer.SerializeToElement(bound);
        check(!json.TryGetProperty(nameof(Target.Report), out _) && !json.TryGetProperty(nameof(Target.CheckResults), out _),
            "Transient diagnostics and results stay out of serialized server settings");
        bound.Report = "已取消";
        check(bound.CheckResults.Count == 0 && bound.Report == "已取消" && server.CheckResults.Count == 2,
            "Changing the report clears only that target's stale preflight details");
    }

    /// <summary>验证版本目录和版本号独立缺失，并检查脚本固定四行协议。</summary>
    /// <param name="check">测试宿主提供的断言及报告委托。</param>
    /// <param name="reject">确认非法行数受到拒绝的断言。</param>
    static void CheckReleases(Action<bool, string> check, Action<Action, string> reject)
    {
        var slots = ReleaseRecord.Parse("releases/new\r\n1.2.3\r\nreleases/legacy\r\n-");
        check(slots.Length == 2 && slots[0].IsCurrent && slots[0].Number == "1.2.3" && slots[0].Path == "releases/new" &&
            !slots[1].IsCurrent && slots[1].HasRelease && slots[1].Number == Language.Translate("版本号未知", "Unknown version") &&
            slots[1].Description.Contains("releases/legacy"), "An older release without version metadata keeps its directory");
        var first = ReleaseRecord.Parse("releases/initial\n1.0.0\n-\n-");
        check(!first[1].HasRelease && first[1].Number == Language.Translate("暂无记录", "No release") &&
            first[1].Path.Length == 0 && !first[1].Description.Contains('\n'), "A first deployment has no previous directory");
        reject(() => ReleaseRecord.Parse("releases/new\n1.2.3\n-"), "Reject truncated release output");
        reject(() => ReleaseRecord.Parse("releases/new\n1.2.3\n-\n-\nextra"), "Reject unexpected release output");
    }
}
