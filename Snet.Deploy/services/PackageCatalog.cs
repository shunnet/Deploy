namespace Snet.Deploy;

/// <summary>维护稳定的包关联，迁移单包记录并阻止同机发布冲突。</summary>
public static class PackageCatalog
{
    /// <summary>旧版每个目标独立迁移，避免自动共享造成误修改。</summary>
    /// <param name="servers">待迁移的旧服务器记录。</param>
    /// <param name="packages">接收生成的部署包。</param>
    public static void Migrate(List<Target> servers, List<PackageProfile> packages)
    {
        var names = packages.Select(p => p.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var suffixes = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var server in servers.Where(t => t.PackageIds is not { Length: > 0 }))
        {
            string label = $"{server.Name} · {server.Service}".Trim();
            string name = label;
            int suffix = suffixes.GetValueOrDefault(label, 2);
            while (!names.Add(name))
                name = $"{label} ({suffix++})";
            suffixes[label] = suffix;
            var package = PackageProfile.From(server, name);
            packages.Add(package);
            server.PackageIds = [package.Id];
            server.ActivePackageId = package.Id;
        }
    }

    /// <summary>按用户绑定的顺序解析所有包，拒绝空关联和丢失的包。</summary>
    /// <param name="server">待解析的服务器。</param>
    /// <param name="packages">可用的部署包清单。</param>
    /// <returns>按绑定顺序排列的部署包。</returns>
    public static PackageProfile[] Resolve(Target server, IReadOnlyList<PackageProfile> packages) =>
        ResolveIndexed(server, packages.ToDictionary(p => p.Id));

    /// <summary>同一批次的所有主机复用一次建立的部署包索引。</summary>
    /// <param name="server">待解析的服务器。</param>
    /// <param name="profiles">以包标识为键的索引。</param>
    /// <returns>按绑定顺序排列的部署包。</returns>
    internal static PackageProfile[] ResolveIndexed(Target server, IReadOnlyDictionary<Guid, PackageProfile> profiles)
    {
        if (server.PackageIds is not { Length: > 0 })
            throw new InvalidDataException(Translate("请至少选择一个部署包，且不能重复", "Select at least one distinct package"));
        var linked = server.PackageIds.ToHashSet();
        if (linked.Count != server.PackageIds.Length)
            throw new InvalidDataException(Translate("请至少选择一个部署包，且不能重复", "Select at least one distinct package"));
        if (server.PackageOverrides == null || server.PackageOverrides.Any(pair =>
            !linked.Contains(pair.Key) || pair.Value is not { IsEmpty: false }))
            throw new InvalidDataException(Translate("服务器专属配置为空或未关联对应部署包", "Empty override or package not assigned to this server"));
        return server.PackageIds.Select(id => profiles.TryGetValue(id, out var profile) ? profile
            : throw new InvalidDataException(Translate("关联的部署包不存在", "Linked package missing"))).ToArray();
    }

    /// <summary>构造各主机生效配置并验证服务、目录与显式监听端点。</summary>
    /// <param name="servers">待绑定的服务器。</param>
    /// <param name="packages">可用的部署包清单。</param>
    /// <returns>每条记录对应的第一个部署包配置。</returns>
    public static List<Target> Materialize(IEnumerable<Target> servers, IReadOnlyList<PackageProfile> packages)
    {
        var profiles = packages.ToDictionary(p => p.Id);
        var index = new DeploymentIndex();
        return servers.Select(server => index.Bind(server, profiles)).ToList();
    }
}
