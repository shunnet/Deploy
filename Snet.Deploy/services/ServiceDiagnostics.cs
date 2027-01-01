using System.Net.Http;
using System.Text.RegularExpressions;

namespace Snet.Deploy;

/// <summary>只诊断已验证 SSH 主机上的指定服务。沿用部署脚本的归属、进程稳定性和回环连接检查。</summary>
internal static class ServiceDiagnostics
{
    // 每次请求单独连接，不跟随跳转，不携带浏览器身份，也不将局域网地址交给系统代理。
    static readonly HttpClient client = new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false, UseProxy = false, UseCookies = false, PooledConnectionLifetime = TimeSpan.Zero,
        ConnectTimeout = TimeSpan.FromSeconds(4), MaxResponseHeadersLength = 32, MaxResponseDrainSize = 0
    }) { Timeout = TimeSpan.FromSeconds(6) };

    /// <summary>共用运维预约已有的连接，单机与批量使用相同的目标、超时、判断和脱敏规则。</summary>
    /// <param name="target">已合并本机覆盖并经审核的运行目标。</param>
    /// <param name="remote">本台服务器独占的 SSH 客户端，由调用方释放。</param>
    /// <param name="timeoutSeconds">包括连接和客户端 HTTP 的总秒数。</param>
    /// <param name="token">停止、断线或关闭窗口时取消。</param>
    /// <returns>不含原始命令、异常、日志、环境变量或 HTTP 正文的报告。</returns>
    internal static async Task<ServiceDiagnosticReport> RunAsync(Target target, Remote remote, int timeoutSeconds,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        target.RequireVerifiedConnection();
        target.Validate();
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(token);
        budget.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));
        var ct = budget.Token;
        try
        {
            await remote.OpenShellAsync(ct).ConfigureAwait(false);
            var variables = Remote.ServiceVariables(target);
            string service;
            bool stable = true;
            try
            {
                var command = Remote.Script("deploy", variables + $"health='{Loopback(target)}'\naction=diagnose\n");
                service = await remote.RunAsync(command, ct, timeoutSeconds).ConfigureAwait(false);
            }
            catch (Exception error) when (!ct.IsCancellationRequested && remote.IsConnected && error is not TimeoutException)
            {
                // deploy.sh 在归属校验后才打印状态。非 2xx 会以非零码退出，同时带回状态和 HTTP 码。
                stable = false;
                service = error.Message;
            }
            int pid = MainProcess(service);
            int port = Listener(target)?.Port ?? 0;
            var inventory = Remote.Script("diagnostics", variables +
                $"runtime='{target.DotnetPath}'\nnet={target.Net}\npid={pid}\nport={port}\n");
            string environment = await remote.RunAsync(inventory, ct, timeoutSeconds).ConfigureAwait(false);
            return await EvaluateAsync(target, stable, service, environment, client, ct).ConfigureAwait(false);
        }
        catch (Exception error)
        {
            token.ThrowIfCancellationRequested();
            if (ct.IsCancellationRequested || error is TimeoutException)
                return new(false, App.Translate("任务超时"));
            return new(false, remote.IsConnected ? App.Translate("DiagnosticReadFailed") : App.Translate("SSHConnectionFailed"));
        }
    }

    /// <summary>只取首个显式监听端点，未配置时不按常见应用端口猜测。</summary>
    /// <param name="target">当前服务器的有效配置。</param>
    /// <returns>已解析的监听地址，未配置则为空。</returns>
    static Uri? Listener(Target target) => Target.ParseListener(target.ListenUrl.Split(';', 2)[0]);

    /// <summary>复用包列表的访问地址规则，客户端请求只使用已配置的服务器地址和首监听协议、端口。</summary>
    /// <param name="target">应用服务器覆盖后的有效目标。</param>
    /// <returns>仅含根路径的浏览器访问地址，不能确定时为空。</returns>
    internal static Uri? ClientAddress(Target target) =>
        new PackageProfile(target.ActivePackageId, "", target).GetVisitAddress(target.Host);

    /// <summary>优先使用独立回环探活路径。仅对明确覆盖本机的首个 HTTP 监听端口补充根路径诊断。</summary>
    /// <param name="target">通过完整配置校验的目标。</param>
    /// <returns>仅供诊断使用的本机地址，不改变部署时健康检查的启用状态。</returns>
    internal static string Loopback(Target target)
    {
        if (target.HealthUrl.Length > 0)
            return target.HealthUrl;
        var listener = Listener(target);
        return listener != null && listener.Host is "localhost" or "127.0.0.1" or "0.0.0.0"
            ? new UriBuilder(listener.Scheme, listener.IsLoopback ? listener.Host : "127.0.0.1", listener.Port).Uri.AbsoluteUri : "";
    }

    /// <summary>只允许 systemd 的正整数主进程号参与端口归属检查。</summary>
    /// <param name="service">服务检查返回的数据或带标准输出的退出错误。</param>
    /// <returns>有效进程号，无法确认时为零。</returns>
    static int MainProcess(string service) =>
        int.TryParse(Regex.Match(service, @"(?:^|\s)MainPID=([1-9][0-9]{0,9})(?:\s|$)").Groups[1].Value, out int pid) ? pid : 0;

    /// <summary>仅在已核验部署进程拥有该端口后访问目标服务器。空地址或无法确认归属时禁止发送请求。</summary>
    /// <param name="target">有效部署配置。</param>
    /// <param name="stable">原有 systemd 稳定性和可选探活检查是否整体通过。</param>
    /// <param name="service">原有诊断的标准输出和退出描述，仅提取约定字段。</param>
    /// <param name="environment">运行环境和端口的枚举结果。</param>
    /// <param name="http">无凭据请求客户端，离线回归使用模拟处理程序。</param>
    /// <param name="token">调用方取消和总截止时间。</param>
    /// <returns>本机与 Windows 的检查结果和各自的排查方向。</returns>
    internal static async Task<ServiceDiagnosticReport> EvaluateAsync(Target target, bool stable, string service,
        string environment, HttpClient http, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        target.RequireVerifiedConnection();
        target.Validate();
        var lines = environment.Split('\n', StringSplitOptions.TrimEntries);
        int pid = MainProcess(service);
        string systemd = Regex.Match(service, @"(?:^|\s)ActiveState=(active|inactive|failed|activating|deactivating|reloading)(?:\s|$)").Groups[1].Value;
        bool active = pid > 0 && systemd == "active";
        int.TryParse(Regex.Match(service, @"\bHTTP ([1-5][0-9]{2})\b").Groups[1].Value, out int localStatus);
        var loopback = Loopback(target);
        bool checkedLocal = loopback.Length != 0;
        bool healthy = !checkedLocal || localStatus is >= 200 and < 300;
        bool owned = active && lines.Contains("port=owned");
        var listener = Listener(target);
        var address = ClientAddress(target);
        int? windows = null;
        if (owned && address != null)
        {
            try
            {
                using var response = await http.GetAsync(address, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
                windows = (int)response.StatusCode;
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested) { windows = 0; }
            catch (HttpRequestException) { windows = 0; }
        }
        token.ThrowIfCancellationRequested();
        bool runtime = lines.Contains("runtime=ok");
        bool access = lines.Contains("access=ok");
        bool space = long.TryParse(lines.FirstOrDefault(line => line.StartsWith("free=", StringComparison.Ordinal))?[5..],
            out long free) && free > 0;
        bool passed = active && stable && healthy && runtime && access && space &&
            (listener == null || windows is >= 200 and < 300);
        string success = App.Translate("成功");
        string skipped = App.Translate("DiagnosticUnconfigured");
        string state = systemd.Length == 0 ? "" : systemd + " · ";
        state += active && (stable || checkedLocal && !healthy)
            ? $"PID {pid}" : App.Translate("DiagnosticServiceFailed");
        string port = listener == null ? skipped : $"{listener.Port} · " + (owned ? App.Translate("DiagnosticListening")
            : lines.Contains("port=other") ? App.Translate("DiagnosticOtherListener")
            : lines.Contains("port=closed") ? App.Translate("DiagnosticClosed") : App.Translate("DiagnosticUnverified"));
        string gpu = lines.Contains("gpu=ok") ? success : lines.Contains("gpu=absent")
            ? App.Translate("DiagnosticNoGpu") : App.Translate("DiagnosticGpuUnavailable");
        string local = !checkedLocal ? skipped : !active ? App.Translate("DiagnosticUnverified")
            : loopback + " · " + HttpResult(localStatus);
        var text = string.Join("\n",
            $"SSH · {success}",
            $"systemd · {target.Unit} · {state}",
            $"TCP · {port}",
            $"Ubuntu · {local}",
            $"Windows · {(listener == null ? skipped : windows == null ? App.Translate("DiagnosticUnverified") : HttpResult(windows.Value))}",
            $".NET {target.Net} · {(runtime ? success : App.Translate("DiagnosticMissingRuntime"))}",
            App.Format("DiagnosticDisk", space ? $"{free} MiB" : App.Translate("DiagnosticDiskFailed")),
            App.Format("DiagnosticAccess", access ? success : App.Translate("DiagnosticAccessFailed")),
            $"GPU · {gpu}");
        return new(passed, MaintenanceReport.Redact(target, text, 8192));
    }

    /// <summary>区分服务器明确拒绝、重定向、其他非成功响应和网络无响应。</summary>
    /// <param name="code">收到的 HTTP 状态码，未收到响应时为零。</param>
    /// <returns>不含响应头和正文的排查提示。</returns>
    static string HttpResult(int code) => code switch
    {
        0 => App.Translate("DiagnosticNoResponse"),
        401 or 403 => $"HTTP {code} · " + App.Translate("DiagnosticAccessPolicy"),
        >= 200 and < 300 => $"HTTP {code}",
        >= 300 and < 400 => $"HTTP {code} · " + App.Translate("DiagnosticRedirect"),
        _ => $"HTTP {code} · " + App.Translate("DiagnosticHttpFailure")
    };
}
