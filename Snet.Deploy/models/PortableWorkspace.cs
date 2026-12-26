namespace Snet.Deploy;

/// <summary>跨设备传输的包目录和服务器列表，不含密码、私钥路径及主机信任信息。</summary>
public sealed record PortableWorkspace(List<PackageProfile> Packages, List<Target> Servers);
