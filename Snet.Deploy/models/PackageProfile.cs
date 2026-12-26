namespace Snet.Deploy;

/// <summary>具有稳定标识的可复用发布配置，不含服务器身份或凭据。</summary>
public sealed record PackageProfile(Guid Id, string Name, Target Settings)
{
    /// <summary>提取允许跨主机共享的发布字段。</summary>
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
    public Target Bind(Target host) => Settings with
    {
        Name = host.Name, Project = host.Project, Host = host.Host, Port = host.Port, User = host.User,
        Secret = host.Secret, Key = host.Key, SudoPassword = host.SudoPassword, Approved = host.Approved, Pin = host.Pin,
        Arch = host.Arch, DotnetPath = host.DotnetPath, PackageIds = host.PackageIds,
        Snapshot = host.Snapshot, History = host.History, SshVerified = host.SshVerified, State = host.State, Report = host.Report, Stage = host.Stage, Interrupted = host.Interrupted
    };

    /// <summary>发布版本缺省时由清单读取。</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string Version => Settings.ReleaseVersion == "" ? Translate("自动", "Auto") : Settings.ReleaseVersion;

    /// <summary>包列表第二行的入口与监听信息。</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string Detail => Settings.Entry + (Settings.ListenUrl == "" ? "" : "  ·  " + Settings.ListenUrl);
}
