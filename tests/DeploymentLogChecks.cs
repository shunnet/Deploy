using Snet.Deploy;

/// <summary>验证同一服务器多程序日志的归属、阶段、百分比和速率。</summary>
internal static class DeploymentLogChecks
{
    /// <summary>交错写入两个程序的进度，确认每条记录只包含对应程序及唯一的服务器名称。</summary>
    internal static void Run()
    {
        const string host = "node+A/B";
        var first = new DeploymentLog(host, "Monitor");
        var second = new DeploymentLog(host, "Gateway");
        var progress = DeploymentLog.Uploading(24L << 20, 40L << 20, 6);
        var lines = new[]
        {
            first.Format(progress),
            second.Format(DeploymentLog.Uploading(10, 10, 1)),
            first.Format(DeploymentLog.Uploaded(40L << 20, 10)),
            DeploymentLog.Server(host) + second.ProgramMessage("failed")
        };
        for (int i = 0; i < lines.Length; i++)
        {
            var parts = lines[i].Split(" - ");
            if (parts.Length != 3 || !parts[0].Contains(host) || lines[i].Split(host).Length != 2 ||
                !parts[1].Contains(i % 2 == 0 ? "Monitor" : "Gateway") || lines[i].Contains(i % 2 == 0 ? "Gateway" : "Monitor"))
                throw new InvalidOperationException("Server and program identities mixed: " + lines[i]);
        }
        if (!lines[0].Contains("60%") || !lines[0].Contains("MiB/s") || lines[0].Contains("SFTP") ||
            !lines[1].Contains("99%") || !lines[2].Contains("100%"))
            throw new InvalidOperationException("Upload progress or confirmation stage was incorrect.");
        Console.WriteLine("OK one server and one program per upload log, 100% only after confirmation");
    }
}
