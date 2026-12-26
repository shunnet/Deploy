namespace Snet.Deploy;

/// <summary>按原顺序登记可导入的记录。一个部署包的来源只读取一次，已绑定和独立的包都需要审核。</summary>
internal sealed class ImportPlan
{
    readonly Dictionary<Guid, PackageProfile> profiles = [];
    readonly Dictionary<Guid, Lazy<bool>> sources = [];
    readonly Dictionary<(string Host, int Port, string User), Target> trusted = [];

    /// <summary>按包标识和主机建立索引，将结构错误限制到关联的审核行。</summary>
    /// <param name="data">已重建标识的交换清单。</param>
    /// <param name="known">本机服务器快照。</param>
    /// <param name="existing">现有部署包清单。</param>
    /// <param name="token">取消后不继续构建索引。</param>
    public ImportPlan(PortableWorkspace data, List<Target> known, List<PackageProfile> existing, CancellationToken token)
    {
        var index = new DeploymentIndex();
        var local = existing.ToDictionary(p => p.Id);
        foreach (var server in known)
        {
            token.ThrowIfCancellationRequested();
            index.Bind(server, local);
            if (server.Approved && !string.IsNullOrEmpty(server.Pin))
                trusted.TryAdd((server.Host.ToUpperInvariant(), server.Port, server.User), server);
        }
        foreach (var issue in data.Issues)
            Rows.Add((new Target { Name = issue.Label }, null, issue.Message));

        var names = existing.Select(p => p.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var linked = data.Servers.SelectMany(s => s.PackageIds).ToHashSet();
        var errors = new Dictionary<Guid, string>();
        foreach (var package in data.Packages)
        {
            token.ThrowIfCancellationRequested();
            var settings = package.Settings with { Name = package.Name, Project = "Package", Host = "localhost" };
            try
            {
                settings.Validate();
                if (!SourceInfo.IsLocalPath(settings.Source) ||
                    !settings.IsZip && !settings.Source.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException(Translate("请选择本机项目或 ZIP 的绝对路径", "Use a local absolute .csproj or ZIP path"));
                if (!names.Add(package.Name))
                    throw new InvalidDataException(Translate("部署包名称已存在", "Duplicate package name"));
                profiles.Add(package.Id, package);
                sources.Add(package.Id, new Lazy<bool>(() => SourceInfo.CheckPrerequisites(settings)));
            }
            catch (Exception error) when (error is InvalidDataException or ArgumentException)
            {
                errors[package.Id] = package.Name + " · " + error.Message;
            }
            if (!linked.Contains(package.Id))
                Rows.Add((settings, package.Id, errors.GetValueOrDefault(package.Id, "")));
        }

        foreach (var server in data.Servers)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                foreach (var id in server.PackageIds)
                    if (errors.TryGetValue(id, out string? error))
                        throw new InvalidDataException(error);
                Rows.Add((index.Bind(server, profiles), null, ""));
            }
            catch (InvalidDataException error) { Rows.Add((server, null, error.Message)); }
        }
    }

    /// <summary>错误行不可勾选。独立包具有包标识，其余为服务器或解析错误。</summary>
    public List<(Target Server, Guid? PackageId, string Error)> Rows { get; } = [];

    /// <summary>检测本机来源和远端依赖。新服务器只读取一次指纹，未绑定包不访问网络。</summary>
    /// <param name="index">当前审核行索引。</param>
    /// <param name="token">关闭审核窗口时取消。</param>
    /// <returns>完整报告和默认是否选中。</returns>
    public async Task<(string Report, bool Passed)> CheckAsync(int index, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var (server, packageId, error) = Rows[index];
        if (error != "")
            return (error, false);
        bool passed = true;
        var report = new List<string>();
        trusted.TryGetValue((server.Host.ToUpperInvariant(), server.Port, server.User), out var account);
        Guid[] ids = packageId.HasValue ? [packageId.Value] : server.PackageIds;
        foreach (var id in ids)
        {
            token.ThrowIfCancellationRequested();
            var package = profiles[id];
            report.Add(package.Name + " / " + package.Settings.Unit);
            bool web = false;
            try
            {
                web = sources[id].Value;
                report.Add(Translate("本地检查通过", "Local check passed") + (web ? " · ASP.NET Core" : ""));
            }
            catch (Exception ex)
            {
                passed = false;
                report.Add(ex.Message);
            }
            if (packageId.HasValue || account == null)
                continue;
            try
            {
                var target = package.Bind(server) with
                {
                    Pin = account.Pin, Key = account.Key, Secret = account.Secret, SudoPassword = account.SudoPassword
                };
                using var remote = new Remote(target);
                var missing = (await remote.DetectAsync(token)).Missing(target.Net, web);
                if (missing != "")
                    throw new InvalidDataException(Translate("请测试连接并安装 ", "Test connection to install ") + missing);
                report.Add(await remote.ApplyAsync("check", Guid.NewGuid().ToString("N"), token));
            }
            catch (Exception ex) when (!token.IsCancellationRequested)
            {
                passed = false;
                report.Add(ex.Message);
            }
        }
        if (!packageId.HasValue && account == null)
        {
            token.ThrowIfCancellationRequested();
            passed = false;
            using var remote = new Remote(server);
            try { report.Add(Translate("待核对 SHA256:", "Verify SHA256:") + await remote.ProbeAsync(token)); }
            catch (Exception ex) when (!token.IsCancellationRequested) { report.Add(ex.Message); }
        }
        token.ThrowIfCancellationRequested();
        return (string.Join("   ·   ", report), passed);
    }
}
