namespace Snet.Deploy;

/// <summary>原子写入包目录、关联和受当前用户保护的本机记录。</summary>
public sealed record LocalWorkspace(List<PackageProfile> Packages, List<LocalTarget> Servers);
