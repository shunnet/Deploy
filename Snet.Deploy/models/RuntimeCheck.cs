namespace Snet.Deploy;

/// <summary>目标版本的运行时和系统工具探测结果。</summary>
/// <param name="Core">基础运行时是否可用。</param>
/// <param name="Web">Web 运行时是否可用。</param>
/// <param name="Python">是否已安装 Python 3。</param>
/// <param name="Flock">是否支持 flock 文件锁。</param>
public sealed record RuntimeCheck(bool Core, bool Web, bool Python, bool Flock)
{
    /// <summary>生成限定的软件包列表，Web 运行时包含基础运行时。</summary>
    /// <param name="major">所需 .NET 主版本。</param>
    /// <param name="web">是否需要 ASP.NET Core。</param>
    /// <returns>缺失的软件包列表，满足要求时为空。</returns>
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
