namespace Snet.Deploy;

/// <summary>维护稳定的包关联，迁移单包记录并阻止同机发布冲突。</summary>
public static class PackageCatalog
{
    /// <summary>旧版每个目标独立迁移，避免自动共享造成误修改。</summary>
    public static void Migrate(List<Target> servers, List<PackageProfile> packages)
    {
        foreach (var server in servers.Where(t => t.PackageIds.Length == 0))
        {
            var package = PackageProfile.From(server, server.Name + " · " + server.Service);
            packages.Add(package);
            server.PackageIds = [package.Id];
        }
    }

    /// <summary>按用户绑定的顺序解析所有包，拒绝空关联和丢失的包。</summary>
    public static PackageProfile[] Resolve(Target server, IReadOnlyList<PackageProfile> packages)
    {
        if (server.PackageIds is not { Length: > 0 } || server.PackageIds.Distinct().Count() != server.PackageIds.Length)
            throw new InvalidDataException(Translate("请至少选择一个部署包，且不能重复", "Select at least one distinct package"));
        return server.PackageIds.Select(id => packages.FirstOrDefault(p => p.Id == id)
            ?? throw new InvalidDataException(Translate("关联的部署包不存在", "Linked package missing"))).ToArray();
    }

    /// <summary>构造各主机生效配置并验证服务、目录与显式监听端点。</summary>
    public static List<Target> Materialize(IEnumerable<Target> servers, IReadOnlyList<PackageProfile> packages)
    {
        var result = new List<Target>();
        var groups = new Dictionary<string, List<Target>>(StringComparer.OrdinalIgnoreCase);
        foreach (var server in servers)
        {
            string key = server.Host + ":" + server.Port;
            if (!groups.TryGetValue(key, out var seen))
                groups[key] = seen = [];
            var profiles = Resolve(server, packages);
            foreach (var profile in profiles)
            {
                var target = profile.Bind(server);
                target.Validate();
                if (seen.Any(other => target.Overlaps(other) || ConflictingUrls(target, other)))
                    throw new InvalidDataException(Translate($"{target.Name} · {profile.Name} 的服务名、目录或端口冲突", $"{target.Name} · {profile.Name}: service, directory or port conflict"));
                seen.Add(target);
            }
            result.Add(profiles[0].Bind(server));
        }
        return result;
    }

    /// <summary>全网卡或相同接口不得占用同一个监听端口。</summary>
    static bool ConflictingUrls(Target first, Target second)
    {
        foreach (var a in first.ListenUrl.Split(';', StringSplitOptions.RemoveEmptyEntries))
            foreach (var b in second.ListenUrl.Split(';', StringSplitOptions.RemoveEmptyEntries))
            {
                var left = new Uri(a);
                var right = new Uri(b);
                if (left.Port == right.Port && (left.Host == right.Host || left.Host == "0.0.0.0" || right.Host == "0.0.0.0" || left.IsLoopback && right.IsLoopback))
                    return true;
            }
        return false;
    }
}
