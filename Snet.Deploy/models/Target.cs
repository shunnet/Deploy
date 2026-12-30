using System.Collections.Immutable;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Snet.Deploy;

/// <summary>
/// 单台 Ubuntu 部署配置。凭据与运行状态不参与跨设备导出。
/// </summary>
public sealed record Target
{
    /// <summary>服务器关联的部署包，按绑定顺序部署，不随当前操作目标变化。</summary>
    public Guid[] PackageIds { get; set; } = [];

    /// <summary>仅保存本机对各关联包显式选择的字段。不可变快照可安全用于编辑副本及后台导出。</summary>
    public ImmutableDictionary<Guid, PackageOverride> PackageOverrides { get; set; } = ImmutableDictionary<Guid, PackageOverride>.Empty;

    /// <summary>
    /// 列表中用于识别服务器的名称。
    /// </summary>
    public string Name { get; set; } = "";

    /// <summary>
    /// 项目分组，限定批量部署的目标集合。
    /// </summary>
    public string Project { get; set; } = "";

    /// <summary>项目内以斜杠分隔的分组路径，留空表示未分组，不影响项目发布范围。</summary>
    public string GroupPath { get; set; } = "";

    /// <summary>用户维护的服务器标签。运行中检测到的硬件信息不进入清单。</summary>
    public string[] Tags { get; set; } = [];

    /// <summary>
    /// SSH 主机名或 IP 地址。
    /// </summary>
    public string Host { get; set; } = "";

    /// <summary>
    /// SSH 端口，范围为 1 至 65535。
    /// </summary>
    public int Port { get; set; } = 22;

    /// <summary>
    /// 非 root 部署用户，也是 systemd 服务运行账户。
    /// </summary>
    public string User { get; set; } = "deploy";

    /// <summary>
    /// 本机项目文件或发布压缩包的绝对路径。
    /// </summary>
    public string Source { get; set; } = "";

    /// <summary>
    /// Ubuntu 上由当前服务独占的发布根目录。
    /// </summary>
    public string Folder { get; set; } = "/opt/snet/monitor";

    /// <summary>
    /// 不含 .service 后缀的服务标识。
    /// </summary>
    public string Service { get; set; } = "snet-monitor";

    /// <summary>
    /// ZIP 根目录下的入口 DLL 文件名。
    /// </summary>
    public string Entry { get; set; } = "";

    /// <summary>
    /// 目标 .NET 主版本，默认 11。
    /// </summary>
    public int Net { get; set; } = 11;

    /// <summary>
    /// 是否在部署时启用服务开机自启。
    /// </summary>
    public bool Enable { get; set; } = true;

    /// <summary>
    /// 使用当前 SSH 用户的 systemd 管理器。未启用 linger 时服务只在用户会话期间可用。
    /// </summary>
    public bool UserService
    {
        get; set;
    }

    /// <summary>
    /// Linux 发布目标的处理器架构。
    /// </summary>
    public string Arch { get; set; } = "x64";

    /// <summary>
    /// 可选的远端回环 HTTP 健康检查地址。
    /// </summary>
    public string HealthUrl { get; set; } = "";

    /// <summary>远端 dotnet 绝对路径，留空自动定位。</summary>
    public string DotnetPath { get; set; } = "";

    /// <summary>传给程序集的普通参数，空格分隔。</summary>
    public string Arguments { get; set; } = "";

    /// <summary>可选 ASP.NET Core 监听地址。</summary>
    public string ListenUrl { get; set; } = "";

    /// <summary>逐行配置的非敏感 systemd 环境变量。</summary>
    public string EnvironmentLines { get; set; } = "";

    /// <summary>手动指定的版本，留空读取包清单。</summary>
    public string ReleaseVersion { get; set; } = "";

    /// <summary>服务说明，空值使用服务名。</summary>
    public string UnitDescription { get; set; } = "";

    /// <summary>服务重启间隔秒数。</summary>
    public int RestartSeconds { get; set; } = 5;

    /// <summary>服务异常退出时是否自动重启，兼容旧版默认策略。</summary>
    public bool RestartOnFailure { get; set; } = true;

    /// <summary>新包包含同名文件时沿用服务器的 appsettings.Production.json，包外文件始终继承。</summary>
    public bool PreserveProduction { get; set; } = true;

    /// <summary>转换为 systemd 支持的重启策略。</summary>
    [JsonIgnore] public string RestartPolicy => !RestartOnFailure ? "no" : AlwaysRestart ? "always" : "on-failure";

    /// <summary>是否始终重启，关闭时仅失败重启。</summary>
    public bool AlwaysRestart
    {
        get; set;
    }

    /// <summary>sudo 密码，仅由本机凭据存储加密持久化。</summary>
    [JsonIgnore] public string SudoPassword { get; set; } = "";

    /// <summary>服务启动命令预览。</summary>
    [JsonIgnore] public string StartCommand => $"{(DotnetPath == "" ? "dotnet" : DotnetPath)} {Folder}/current/{Entry} {Arguments}".TrimEnd();

    /// <summary>检查版本是否能作为发布目录标识。</summary>
    /// <param name="version">待校验的版本标识。</param>
    /// <returns>可作为安全版本标识时返回真。</returns>
    public static bool ValidVersion(string version) => Regex.IsMatch(version, @"\A[A-Za-z0-9][A-Za-z0-9_.+-]{0,95}\z");

    /// <summary>
    /// 已在本机核对的 SSH 主机指纹，跨机导入时须重新核对。
    /// </summary>
    [JsonIgnore] public string Pin { get; set; } = "";

    /// <summary>
    /// SSH 密码或私钥口令，不随目标导出。
    /// </summary>
    [JsonIgnore] public string Secret { get; set; } = "";

    /// <summary>
    /// 当前设备上的私钥路径，不进入导出文件。
    /// </summary>
    [JsonIgnore] public string Key { get; set; } = "";

    /// <summary>本次连接的系统快照，仅在内存中保存。</summary>
    [JsonIgnore] public HostSnapshot? Snapshot { get; set; }

    /// <summary>当前进程中已验证此服务器的 SSH 身份，不随配置保存或导出。</summary>
    [JsonIgnore] public bool SshVerified { get; set; }

    /// <summary>同一主机在当前工作区的稳定标识，切换服务时保留。</summary>
    [JsonIgnore] public Guid SessionId { get; set; } = Guid.NewGuid();

    /// <summary>当前管理的服务所属包，与批量发布顺序独立。</summary>
    [JsonIgnore] public Guid ActivePackageId { get; set; }

    /// <summary>最近一次部署结果，供统计和重试使用。</summary>
    [JsonIgnore] public DeploymentOutcome LastDeployment { get; set; }

    /// <summary>最近部署的错误，诊断操作不会清除。</summary>
    [JsonIgnore] public string LastDeploymentError { get; set; } = "";

    /// <summary>列表展示的最近操作状态。</summary>
    [JsonIgnore] public string State { get; set; } = "待连接";

    /// <summary>本次发布到达的阶段，零表示尚未开始。</summary>
    [JsonIgnore] public int Stage { get; set; }

    /// <summary>记录最近一次发布中断的阶段，其他操作不清除。</summary>
    [JsonIgnore] public bool Interrupted { get; set; }

    /// <summary>
    /// 最近一次预检的详细结果或操作错误。
    /// </summary>
    [JsonIgnore]
    public string Report
    {
        get => CheckResults.Count == 0 ? field : string.Join("\n\n", CheckResults.Select(item => item.Report));
        set
        {
            field = value;
            CheckResults = [];
        }
    } = "尚未检查";

    /// <summary>当前主机最近一次完整预检的逐包结果，重新连接、取消或修改配置时随报告失效。</summary>
    [JsonIgnore] internal IReadOnlyList<PreflightResult> CheckResults { get; set; } = [];

    /// <summary>
    /// 有序资源样本，切换真实服务器时重新采集。
    /// </summary>
    [JsonIgnore] public List<Sample> History { get; set; } = [];

    /// <summary>
    /// 本机用户是否已确认导入来源及部署参数。
    /// </summary>
    [JsonIgnore]
    public bool Approved
    {
        get; set;
    }

    /// <summary>
    /// 包含 .service 后缀的完整 systemd 单元名。
    /// </summary>
    [JsonIgnore] public string Unit => Service + ".service";

    /// <summary>
    /// 是否直接使用发布包并跳过本机构建。
    /// </summary>
    [JsonIgnore] public bool IsZip => Source.EndsWith(".zip", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// 按主机名称和 SSH 端口判断是否为同一连接目标。
    /// </summary>
    /// <param name="b">用于比较的另一台服务器。</param>
    /// <returns>满足上述条件时返回真。</returns>
    public bool SameHost(Target b) => Port == b.Port && Host.Equals(b.Host, StringComparison.OrdinalIgnoreCase);

    /// <summary>在认证前明确显示登录目标，避免将表单中的凭据用于未经确认的新端点。</summary>
    /// <param name="fingerprint">本次握手读取的 SSH 主机指纹。</param>
    /// <returns>编辑器和服务器列表共用的确认文案，不包含密码、口令或密钥路径。</returns>
    internal string HostKeyPrompt(string fingerprint)
    {
        string host = Host.Contains(':') ? $"[{Host}]" : Host;
        return $"{User}@{host}:{Port}\nSHA256:{fingerprint}\n\n" +
            Translate("请与管理员核对指纹。确认后将使用当前凭据登录上述服务器。",
                "Verify the fingerprint with the administrator. Confirm to sign in to this server with the current credentials.");
    }

    /// <summary>
    /// 判断同一 SSH 目标上是否存在同名服务、相同目录或父子目录冲突。
    /// </summary>
    /// <param name="b">用于比较的另一台服务器。</param>
    /// <returns>满足上述条件时返回真。</returns>
    public bool Overlaps(Target b) => SameHost(b) && (Service == b.Service || Folder == b.Folder ||
        Folder.StartsWith(b.Folder + "/", StringComparison.Ordinal) || b.Folder.StartsWith(Folder + "/", StringComparison.Ordinal));

    /// <summary>打开命令台或修改网络前再次确认端点、当前会话的认证和用户批准的指纹。</summary>
    internal void RequireVerifiedConnection()
    {
        ValidateConnection();
        if (!SshVerified || !Approved || string.IsNullOrWhiteSpace(Pin))
            throw new InvalidOperationException(Translate("请先测试 SSH 连接并确认主机指纹。", "Test SSH and verify the host key first."));
    }

    /// <summary>只验证 SSH 端点和账户，允许在填写发布信息前测试连接。</summary>
    public void ValidateConnection()
    {
        if (!Match(Host, @"[a-zA-Z0-9.:_-]+") || Port is < 1 or > 65535 || !Match(User, "[a-z_][a-z0-9_-]*") || User == "root")
            throw new InvalidDataException(Translate("请填写有效主机、端口和非 root 部署用户", "Enter a valid host, port and non-root deployment user"));
    }

    /// <summary>
    /// 检查 SSH 地址、部署用户、目录、服务名和健康检查参数，拒绝不符合规则的远程命令输入。
    /// </summary>
    public void Validate()
    {
        ValidateConnection();
        ServerGroups.Validate(this);
        if (string.IsNullOrWhiteSpace(Name) || string.IsNullOrWhiteSpace(Project) || string.IsNullOrWhiteSpace(Source))
            throw new InvalidDataException(Translate("请填写服务器、项目、路径、主机、有效端口和非 root 部署用户", "Enter name, project, source, host, valid port and non-root deploy user"));
        if (!Match(Service, "[A-Za-z0-9][A-Za-z0-9_-]{0,120}") || !Match(Entry, @"[A-Za-z0-9_][A-Za-z0-9_.-]*\.dll"))
            throw new InvalidDataException(Translate("服务名只含字母、数字、横线和下划线，入口示例为 Monitor.dll", "Use letters, numbers, underscores or hyphens for the service, and an entry such as Monitor.dll"));
        if (!Match(Folder, "(/(opt|srv|home|var/www))(/[A-Za-z0-9_-][A-Za-z0-9_.-]*)+") || Arch is not ("x64" or "arm64") || Net is < 6 or > 30)
            throw new InvalidDataException(Translate("请指定 /opt、/srv、/home、/var/www 下的独立子目录和有效运行环境", "Choose a dedicated subdirectory in /opt, /srv, /home or /var/www and a valid runtime"));
        ValidateStartup();
        if (HealthUrl != "" && (!Match(HealthUrl, @"https?://(localhost|127\.0\.0\.1)(:[0-9]{1,5})?(/[A-Za-z0-9_./-]*)?") ||
            !Uri.TryCreate(HealthUrl, UriKind.Absolute, out var health) || health.Port is < 1 or > 65535))
            throw new InvalidDataException(Translate("健康检查仅支持 localhost 或 127.0.0.1 的 HTTP(S) 地址，端口范围 1–65535", "Use HTTP(S) on localhost or 127.0.0.1 with port 1–65535"));
    }

    /// <summary>验证单行部署参数，拒绝换行尾缀。</summary>
    /// <param name="s">需校验的部署参数。</param>
    /// <param name="pat">匹配整个参数的正则表达式。</param>
    /// <returns>长度和字符均满足规则时返回真。</returns>
    static bool Match(string? s, string pat) => s is { Length: > 0 and < 512 } && Regex.IsMatch(s, @"\A" + pat + @"\z");

    /// <summary>按部署配置规则解析一条带明确端口的 HTTP 或 HTTPS 监听地址。</summary>
    /// <param name="address">单个监听地址，不含分号。</param>
    /// <returns>合法地址，缺少端口或格式不正确时返回空。</returns>
    internal static Uri? ParseListener(string address) =>
        Match(address, @"https?://[A-Za-z0-9.-]+:[0-9]{1,5}") &&
        Uri.TryCreate(address, UriKind.Absolute, out var uri) && uri.Port > 0 ? uri : null;

    /// <summary>验证启动字段，整段编辑时无需先填写 SSH 地址。</summary>
    public void ValidateStartup()
    {
        if (UnitDescription == null || UnitDescription != "" && !Match(UnitDescription, @"[\p{L}\p{N} ._:/()-]+") ||
            RestartSeconds is < 0 or > 86400 || !Match(Entry, @"[A-Za-z0-9_][A-Za-z0-9_.-]*\.dll"))
            throw new InvalidDataException(Translate("请检查服务说明、入口 DLL 和重启间隔（0–86400 秒）", "Check description, DLL and restart delay (0–86400 s)"));
        if (DotnetPath != "" && !Match(DotnetPath, @"(/[A-Za-z0-9_.-]+)*/dotnet") ||
            ReleaseVersion != "" && !ValidVersion(ReleaseVersion) ||
            Arguments != "" && !Match(Arguments, @"[A-Za-z0-9_:./=,+@ -]+"))
            throw new InvalidDataException(Translate("请检查 dotnet 路径、版本和参数，不支持 shell 表达式", "Check runtime, version and arguments. No shell syntax."));
        if (ListenUrl is not { Length: < 512 } || ListenUrl != "" && ListenUrl.Split(';').Any(address => ParseListener(address) == null))
            throw new InvalidDataException(Translate("请填写有效监听地址和端口，如 http://0.0.0.0:7000，多个地址用分号分隔", "Use a URL and port, e.g. http://0.0.0.0:7000. Separate URLs with semicolons."));
        if (EnvironmentLines is not { Length: <= 4096 } || EnvironmentLines.Split('\n', StringSplitOptions.RemoveEmptyEntries).Any(line =>
            !Match(line, @"[A-Za-z_][A-Za-z0-9_]*=[A-Za-z0-9_:/.,+=@ -]*") ||
            Regex.IsMatch(line.Split('=')[0], "(?i)password|secret|token|privatekey|apikey|^ASPNETCORE_URLS$")))
            throw new InvalidDataException(Translate("环境变量每行 NAME=value，仅限非敏感值。监听地址使用 ASPNETCORE_URLS。", "Use one non-secret NAME=value per line. Use ASPNETCORE_URLS for the listen URL."));
    }

    /// <summary>
    /// 校验本地路径和文件类型，ZIP 来源还检查入口及目标框架。
    /// </summary>
    public void CheckSource() => CheckSource(CancellationToken.None);

    /// <summary>检查发布来源并复用压缩包运行时清单的读取结果。</summary>
    /// <param name="token">取消本次来源检查。</param>
    /// <returns>ZIP 依赖 ASP.NET Core 时返回真，项目文件由调用方单独解析。</returns>
    internal bool CheckSource(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        Validate();
        if (!SourceInfo.IsLocalPath(Source) || !File.Exists(Source))
            throw new FileNotFoundException(Translate("项目或 ZIP 不存在，请重新选择本机路径", "Project or ZIP missing. Select a local file."));
        if (IsZip)
            return Package.Check(Source, Entry, Net, token);
        if (!Source.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException(Translate("请选择 .csproj 或 .zip", "Choose a .csproj or .zip"));
        return false;
    }
}
