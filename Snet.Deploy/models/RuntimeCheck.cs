namespace Snet.Deploy;

/// <summary>目标版本的运行时和系统工具探测结果。</summary>
public sealed record RuntimeCheck(bool Core, bool Web, bool Python, bool Flock)
{
    /// <summary>生成限定的软件包列表，Web 运行时包含基础运行时。</summary>
    public string Missing(int major, bool web)
    {
        var packages = new List<string>();
        if (!Core || web && !Web)
            packages.Add($"dotnet-sdk-{major}.0");
        if (!Python)
            packages.Add("python3");
        if (!Flock)
            packages.Add("util-linux");
        return string.Join(" ", packages);
    }
}
