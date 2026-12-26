namespace Snet.Deploy;

/// <summary>按主机增量登记服务、目录及端口，整行通过才占用资源，错误行不会阻塞后续有效服务器。</summary>
internal sealed class DeploymentIndex
{
    readonly HashSet<(string Host, string Service)> services = [];
    readonly HashSet<(string Host, string Path)> folders = [];
    readonly HashSet<(string Host, string Path)> ancestors = [];
    readonly HashSet<(string Host, int Port)> ports = [];
    readonly HashSet<(string Host, int Port)> wildcards = [];
    readonly HashSet<(string Host, int Port, string Address)> endpoints = [];

    /// <summary>验证并登记该主机的所有包，先检查行内冲突，再检查与已接纳行的冲突。</summary>
    /// <param name="server">待绑定的服务器。</param>
    /// <param name="profiles">部署包标识索引。</param>
    /// <returns>服务器绑定的第一个服务。</returns>
    public Target Bind(Target server, IReadOnlyDictionary<Guid, PackageProfile> profiles)
    {
        var packages = PackageCatalog.ResolveIndexed(server, profiles);
        var targets = packages.Select(package => package.Bind(server)).ToArray();
        var pending = targets.Length > 1 ? new DeploymentIndex() : null;
        string host = $"{server.Host?.ToUpperInvariant()}:{server.Port}";
        for (int i = 0; i < targets.Length; i++)
        {
            var target = targets[i];
            target.Validate();
            if (Conflicts(host, target) || pending?.Conflicts(host, target) == true)
                throw new InvalidDataException(Translate($"{target.Name} · {packages[i].Name} 的服务名、目录或端口冲突",
                    $"{target.Name} · {packages[i].Name}: service, directory or port conflict"));
            pending?.Add(host, target);
        }
        foreach (var target in targets)
            Add(host, target);
        return targets[0];
    }

    /// <summary>匹配完整路径边界、父子目录、通配监听和回环接口。</summary>
    /// <param name="host">规范化的主机与 SSH 端口组合。</param>
    /// <param name="target">已验证的服务目标。</param>
    /// <returns>该服务与已登记资源冲突时为真。</returns>
    bool Conflicts(string host, Target target)
    {
        if (services.Contains((host, target.Service)) || folders.Contains((host, target.Folder)) ||
            ancestors.Contains((host, target.Folder)) || Parents(target.Folder).Any(path => folders.Contains((host, path))))
            return true;
        foreach (var (port, address) in Listeners(target.ListenUrl))
            if (wildcards.Contains((host, port)) || address == "0.0.0.0" && ports.Contains((host, port)) ||
                endpoints.Contains((host, port, address)))
                return true;
        return false;
    }

    /// <summary>只登记通过冲突检查的资源。</summary>
    /// <param name="host">规范化的主机与 SSH 端口组合。</param>
    /// <param name="target">已验证的服务目标。</param>
    void Add(string host, Target target)
    {
        services.Add((host, target.Service));
        folders.Add((host, target.Folder));
        foreach (var path in Parents(target.Folder))
            ancestors.Add((host, path));
        foreach (var (port, address) in Listeners(target.ListenUrl))
        {
            ports.Add((host, port));
            if (address == "0.0.0.0")
                wildcards.Add((host, port));
            endpoints.Add((host, port, address));
        }
    }

    /// <summary>按路径段枚举父目录，避免相似前缀误判。</summary>
    /// <param name="folder">规范化的发布目录。</param>
    /// <returns>从上至下的父目录。</returns>
    static IEnumerable<string> Parents(string folder)
    {
        for (int slash = folder.IndexOf('/', 1); slash > 0; slash = folder.IndexOf('/', slash + 1))
            yield return folder[..slash];
    }

    /// <summary>对同一回环接口的不同写法使用统一标识。</summary>
    /// <param name="urls">分号分隔的监听地址。</param>
    /// <returns>各个端口和接口的组合。</returns>
    static IEnumerable<(int Port, string Address)> Listeners(string urls)
    {
        foreach (var value in urls.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            var address = new Uri(value);
            yield return (address.Port, address.IsLoopback ? "localhost" : address.Host);
        }
    }
}
