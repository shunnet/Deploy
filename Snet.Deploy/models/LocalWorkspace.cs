namespace Snet.Deploy;

/// <summary>原子写入包目录、关联和受当前用户保护的本机记录。</summary>
/// <param name="Packages">可复用的部署包清单。</param>
/// <param name="Servers">包含本机信任信息的服务器记录。</param>
public sealed record LocalWorkspace(List<PackageProfile> Packages, List<LocalTarget> Servers)
{
    /// <summary>项目内显式创建的组，可先建空组再拖入服务器。</summary>
    public ServerGroupPath[] Groups { get; init; } = [];
}
