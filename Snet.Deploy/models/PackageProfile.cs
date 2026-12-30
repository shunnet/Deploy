namespace Snet.Deploy;

/// <summary>具有稳定标识的可复用发布配置，不含服务器身份或凭据。</summary>
/// <param name="Id">部署包绑定标识。</param>
/// <param name="Name">可读的部署包名称。</param>
/// <param name="Settings">不包含 SSH 身份的发布设置。</param>
public sealed record PackageProfile(Guid Id, string Name, Target Settings)
{
    /// <summary>提取允许跨主机共享的发布字段。</summary>
    /// <param name="t">提供发布配置的目标。</param>
    /// <param name="name">部署包显示名称。</param>
    /// <param name="id">已有包的稳定标识，新增时自动生成。</param>
    /// <returns>只保留可复用发布字段的部署包。</returns>
    public static PackageProfile From(Target t, string name, Guid? id = null) => new(id ?? Guid.NewGuid(), name.Trim(), new Target
    {
        Source = t.Source, Entry = t.Entry, Folder = t.Folder, Service = t.Service,
        Arguments = t.Arguments, ListenUrl = t.ListenUrl, HealthUrl = t.HealthUrl,
        Net = t.Net, Enable = t.Enable, UserService = t.UserService, EnvironmentLines = t.EnvironmentLines,
        ReleaseVersion = t.ReleaseVersion, RestartSeconds = t.RestartSeconds,
        RestartOnFailure = t.RestartOnFailure, AlwaysRestart = t.AlwaysRestart,
        PreserveProduction = t.PreserveProduction, UnitDescription = t.UnitDescription
    });

    /// <summary>运行时才将发布数据与本机保存的 SSH 身份组合。</summary>
    /// <param name="host">提供主机身份与会话的目标。</param>
    /// <returns>关联当前包的执行副本。</returns>
    public Target Bind(Target host) => EffectiveSettings(host) with
    {
        Name = host.Name, Project = host.Project, Host = host.Host, Port = host.Port, User = host.User,
        GroupPath = host.GroupPath, Tags = [.. host.Tags],
        Secret = host.Secret, Key = host.Key, SudoPassword = host.SudoPassword, Approved = host.Approved, Pin = host.Pin,
        ActivePackageId = Id, SessionId = host.SessionId,
        LastDeployment = host.LastDeployment, LastDeploymentError = host.LastDeploymentError,
        Arch = host.Arch, DotnetPath = host.DotnetPath, PackageIds = host.PackageIds, PackageOverrides = host.PackageOverrides,
        Snapshot = host.Snapshot, History = host.History, SshVerified = host.SshVerified, State = host.State,
        Report = host.Report, CheckResults = host.CheckResults, Stage = host.Stage, Interrupted = host.Interrupted
    };

    /// <summary>获取指定服务器上的生效发布设置，不写回共享包或复制 SSH 凭据。</summary>
    /// <param name="host">提供专属配置的服务器。</param>
    /// <returns>未覆盖时为共享设置，否则为按字段合并的独立副本。</returns>
    internal Target EffectiveSettings(Target host) =>
        host.PackageOverrides.TryGetValue(Id, out var custom) ? custom.Apply(Settings) : Settings;

    /// <summary>沿用启动配置中的首个协议和端口，用服务器地址替换本地监听地址。</summary>
    /// <param name="host">所选服务器的 IP 地址或主机名，不含 SSH 端口。</param>
    /// <returns>在客户端浏览器打开的地址，主机或监听配置不可用时返回空。</returns>
    internal Uri? GetVisitAddress(string? host)
    {
        if (string.IsNullOrWhiteSpace(host) || Uri.CheckHostName(host) == UriHostNameType.Unknown ||
            Settings.ListenUrl is not { Length: > 0 and < 512 } urls ||
            Target.ParseListener(urls.Split(';', 2)[0]) is not { } listener)
            return null;
        var address = new UriBuilder(listener.Scheme, host, listener.Port).Uri;
        return address.Host is "0.0.0.0" or "[::]" ? null : address;
    }

    /// <summary>发布版本缺省时由清单读取。</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string Version => Settings.ReleaseVersion == "" ? Translate("自动", "Auto") : Settings.ReleaseVersion;

    /// <summary>包列表第二行的入口与监听信息。</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string Detail => Settings.Entry + (Settings.ListenUrl == "" ? "" : "  ·  " + Settings.ListenUrl);
}
