namespace Snet.Deploy;

/// <summary>跨设备传输的包目录和服务器列表，不含密码、私钥路径及主机信任信息。</summary>
/// <param name="Packages">独立的部署包清单。</param>
/// <param name="Servers">使用包标识关联的服务器。</param>
public sealed record PortableWorkspace(List<PackageProfile> Packages, List<Target> Servers)
{
    /// <summary>随清单交换的项目内分组。服务器自身的分组路径无需依赖此目录。</summary>
    public ServerGroupPath[] Groups { get; init; } = [];

    /// <summary>仅在当前导入审核中显示的格式错误，不随配置保存或再次导出。</summary>
    internal List<(string Label, string Message)> Issues { get; } = [];
}
