namespace Snet.Deploy;

/// <summary>演示数据和真实配置隔离。</summary>
internal sealed partial class MainWindowModel
{

    /// <summary>创建两个项目及九十个采样点，不访问本机服务器配置。</summary>
    void Demo()
    {
        for (int n = 1; n <= 8; n++)
        {
            var t = new Target
            {
                Name = Translate($"监控节点 {n:00}", $"Monitor {n:00}"),
                Host = $"192.168.10.{10 + n}",
                Project = n <= 4 ? "Monitoring" : "Gateway",
                Entry = "Monitor.dll",
                Source = @"D:\Publish\Monitor.zip",
                ListenUrl = "http://127.0.0.1:7000",
                DotnetPath = "/usr/share/dotnet/dotnet",
                EnvironmentLines = "NO_PROXY=localhost,127.0.0.1",
                Stage = n is 1 or 2 ? 4 : 0,
                Interrupted = n == 2,
                LastDeployment = n switch { 1 => DeploymentOutcome.Running, 2 => DeploymentOutcome.Failed, _ => DeploymentOutcome.None },
                SshVerified = n != 8,
                State = n switch { 1 => "部署中", 2 => "部署失败", 8 => "离线", _ => "已连接" }
            };
            for (int i = 0; i < 90; i++)
                t.History.Add(new Sample(35 + 10 * Math.Sin(i * .34) + 4 * Math.Cos(i * 1.23), 56 + 6 * Math.Sin(i * .2), 64, "216 / 512 GiB",
                    [new Card("GPU 0 · RTX 4090", 64 + 15 * Math.Cos(i * .39), 16 + Math.Sin(i * .21), 24, "68")], DateTime.Now.AddSeconds((i - 89) * 2)));
            t.Snapshot = new($"demo-{n:00}", "Ubuntu 24.04 LTS", "6.8.0-52-generic", "x86_64",
                "AMD EPYC 7543P", 32, 64, TimeSpan.FromHours(77), t.History[^1]);
            items.Add(t);
        }
        Log(Translate("监控节点 01 · 主机指纹已核对", "Monitor 01 · Host fingerprint verified"), "SSH", items[0]);
        var context = new DeploymentLog(items[0].Name, "Monitor");
        Log(context.Format(Translate("正在准备部署包", "Preparing package")), "Build", items[0]);
        Log(new DeploymentLog(items[1].Name, "Gateway").Format(Translate("健康检查超时", "Health check timed out")), "Error", items[1]);
        Log(context.Format(DeploymentLog.Uploading(24L << 20, 40L << 20, 6)), "SFTP", items[0]);
        Log(context.Format(DeploymentLog.Uploaded(40L << 20, 10)), "SFTP", items[0]);
        Log(context.Format(Translate("安装并验证服务", "Installing and verifying service")), "Deploy", items[0]);

    }

}
