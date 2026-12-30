using System.Text.Json.Serialization;

namespace Snet.Deploy;

/// <summary>服务器与共享包之间的局部设置。空引用表示继承，空文本与关闭开关都是显式选择。</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record PackageOverride
{
    /// <summary>首个监听地址的 IP 或主机名，不含协议和端口。</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ListenHost { get; init; }

    /// <summary>首个监听端口，不影响其他监听地址。</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? ListenPort { get; init; }

    /// <summary>该服务器上的独立发布根目录。</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Folder { get; init; }

    /// <summary>不含 .service 后缀的服务名。</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Service { get; init; }

    /// <summary>整段替换的非敏感环境变量，空文本表示清空。监听地址由专用字段生成。</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? EnvironmentLines { get; init; }

    /// <summary>传给入口程序集的参数，空文本表示清空。</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Arguments { get; init; }

    /// <summary>本机回环健康检查地址，空文本仅检查服务状态。</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? HealthUrl { get; init; }

    /// <summary>是否随系统或用户会话启动。</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? Enable { get; init; }

    /// <summary>是否在异常退出时自动重启。</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? RestartOnFailure { get; init; }

    /// <summary>全部继承时不需要存储此记录。</summary>
    [JsonIgnore]
    public bool IsEmpty => ListenHost == null && ListenPort == null && Folder == null && Service == null &&
        EnvironmentLines == null && Arguments == null && HealthUrl == null && Enable == null && RestartOnFailure == null;

    /// <summary>以共享包为基准重新计算生效字段，始终保留来源、框架、入口和其他共享设置。</summary>
    /// <param name="settings">未叠加专属配置的共享包设置。</param>
    /// <returns>独立的发布副本，完整主机及冲突校验由绑定流程完成。</returns>
    public Target Apply(Target settings)
    {
        var environment = EnvironmentLines?.ReplaceLineEndings("\n");
        if (environment != null)
        {
            if (environment.Length > 4096)
                throw new InvalidDataException(Translate("专属环境变量不能超过 4096 个字符", "Environment overrides cannot exceed 4096 characters"));
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var line in environment.Split('\n', StringSplitOptions.RemoveEmptyEntries))
                if (!names.Add(line.Split('=', 2)[0]))
                    throw new InvalidDataException(Translate("专属环境变量名称不能重复", "Duplicate variable name in server overrides"));
        }
        return settings with
        {
            ListenUrl = ApplyListener(settings.ListenUrl),
            HealthUrl = HealthUrl ?? InheritHealthUrl(settings, ListenPort),
            Folder = Folder ?? settings.Folder,
            Service = Service ?? settings.Service,
            EnvironmentLines = environment ?? settings.EnvironmentLines,
            Arguments = Arguments ?? settings.Arguments,
            Enable = Enable ?? settings.Enable,
            RestartOnFailure = RestartOnFailure ?? settings.RestartOnFailure
        };
    }

    /// <summary>只替换首个监听地址的指定部分。无原始监听时需要完整端点并使用 HTTP。</summary>
    /// <param name="urls">共享包的分号分隔监听地址。</param>
    /// <returns>保留原协议与其余端点的监听地址。</returns>
    string ApplyListener(string urls)
    {
        if (ListenHost == null && ListenPort == null)
            return urls;
        if (urls == null || urls.Length == 0 && (ListenHost == null || ListenPort == null))
            throw new InvalidDataException(Translate("部署包没有监听地址，请同时设置启动 IP 和端口", "Set both host and port when the package has no listener"));
        var parts = urls.Split(';', 2);
        var first = Target.ParseListener(parts[0]);
        var endpoint = $"{first?.Scheme ?? "http"}://{ListenHost ?? first?.Host}:{ListenPort ?? first?.Port}";
        if (urls.Length != 0 && first == null || Target.ParseListener(endpoint) is not { } listener)
            throw new InvalidDataException(Translate("请检查启动 IP 和端口（1–65535）", "Check the listen host and port (1–65535)"));
        if (parts.Length == 1)
            return endpoint;
        // DeploymentIndex 校验服务之间的占用。首地址变化时还要与本服务未修改的地址比较。
        foreach (var value in parts[1].Split(';'))
        {
            var other = Target.ParseListener(value);
            if (other == null || listener.Port == other.Port && (listener.Host == "0.0.0.0" || other.Host == "0.0.0.0" ||
                listener.Host == other.Host || listener.IsLoopback && other.IsLoopback))
                throw new InvalidDataException(Translate("请检查部署包的其他监听地址，不能与首地址冲突", "Check the remaining listeners for conflicts with the first URL"));
        }
        return endpoint + ";" + parts[1];
    }

    /// <summary>继承的健康检查仅在端口与原首监听相同时跟随新端口，独立检查端口保持不变。</summary>
    /// <param name="settings">共享发布设置。</param>
    /// <param name="port">本机指定的首监听端口。</param>
    /// <returns>保留回环地址、协议和原路径的健康检查地址。</returns>
    internal static string InheritHealthUrl(Target settings, int? port)
    {
        if (port is not (>= 1 and <= 65535) || string.IsNullOrEmpty(settings.HealthUrl) ||
            string.IsNullOrEmpty(settings.ListenUrl) || Target.ParseListener(settings.ListenUrl.Split(';', 2)[0]) is not { } first ||
            port == first.Port || !Uri.TryCreate(settings.HealthUrl, UriKind.Absolute, out var check) || check.Port != first.Port)
            return settings.HealthUrl;
        int path = settings.HealthUrl.IndexOf('/', check.Scheme.Length + Uri.SchemeDelimiter.Length);
        return $"{check.Scheme}://{check.Host}:{port}" + (path < 0 ? "" : settings.HealthUrl[path..]);
    }
}
