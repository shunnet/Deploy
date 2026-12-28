using Snet.Deploy;

/// <summary>离线验证部署包访问地址只使用所选主机和该包的监听配置。</summary>
internal static class PackageVisitChecks
{
    /// <summary>覆盖多包、主机切换、默认端口及非法地址，不请求外部服务。</summary>
    /// <param name="check">测试宿主提供的断言及报告委托。</param>
    public static void Run(Action<bool, string> check)
    {
        const string host = "192.0.2.7";
        var server = new Target
        {
            Host = host, Port = 2222, ListenUrl = "http://0.0.0.0:8888",
            HealthUrl = "http://127.0.0.1:9999/health"
        };
        var primary = PackageProfile.From(server, "Monitor");
        var other = PackageProfile.From(server with { ListenUrl = "http://127.0.0.1:8868" }, "Gateway");
        check(primary.GetVisitAddress(server.Host)?.AbsoluteUri == "http://192.0.2.7:8888/" &&
            other.GetVisitAddress(server.Host)?.AbsoluteUri == "http://192.0.2.7:8868/",
            "Package visit uses each listener port instead of SSH, active package or health port");
        check(other.GetVisitAddress("node.local")?.AbsoluteUri == "http://node.local:8868/" &&
            other.GetVisitAddress("2001:db8::7")?.AbsoluteUri == "http://[2001:db8::7]:8868/",
            "Package visit supports DNS and IPv6 hosts");
        var secure = PackageProfile.From(server with { ListenUrl = "https://localhost:8443;http://0.0.0.0:8080" }, "Secure");
        check(secure.GetVisitAddress(host)?.AbsoluteUri == "https://192.0.2.7:8443/",
            "Package visit follows the first configured protocol and port");
        foreach (string endpoint in new[] { "http://localhost:80", "https://localhost:443", "http://localhost:1", "http://localhost:65535" })
        {
            var package = PackageProfile.From(server with { ListenUrl = endpoint }, "Boundary");
            check(package.GetVisitAddress(host)?.Port == new Uri(endpoint).Port, "Package visit accepts " + endpoint);
        }
        string?[] invalidHosts = [null, "", " ", "0.0.0.0", "::", "node/path", "name@host", "host:2222", "https://example.org"];
        check(invalidHosts.All(value => primary.GetVisitAddress(value) == null), "Package visit rejects missing or invalid server hosts");
        string[] invalidListeners = ["", "http://localhost", "http://localhost:0", "http://localhost:65536",
            "http://localhost:8080/file", "ftp://localhost:80", "file:///tmp/app", "http://user@localhost:8000"];
        check(invalidListeners.All(value => PackageProfile.From(server with { ListenUrl = value }, "Invalid").GetVisitAddress(host) == null),
            "Package visit requires HTTP or HTTPS and an explicit valid port");
    }
}
