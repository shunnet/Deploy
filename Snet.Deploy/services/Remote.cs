using System.IO.Compression;
using System.Text;
using Renci.SshNet;

namespace Snet.Deploy;

/// <summary>
/// 对单个目标建立固定主机指纹的 SSH 和 SFTP 会话。
/// </summary>
/// <param name="t">当前操作的服务器。</param>
public sealed class Remote(Target t) : IDisposable, IAsyncDisposable
{
    readonly List<IDisposable> resources = [];
    SshClient? client;
    string? received;

    /// <summary>上传开始时将本包的写入确认记录交给当前服务器的连接监视器。</summary>
    internal Action<UploadProgress>? TrackUpload { get; init; }

    /// <summary>每个部署目录允许配置的最大备份保留数。</summary>
    internal const int MaximumBackupRetention = 100;

    /// <summary>当前部署会话的备份保留数，零表示关闭清理。该值不进入服务器或部署包配置。</summary>
    internal int BackupRetentionLimit
    {
        get;
        init => field = value is >= 0 and <= MaximumBackupRetention ? value : throw new InvalidDataException(
            App.Translate("备份保留数量超出范围"));
    }

    /// <summary>
    /// 在后台创建本次登录独享的参数。所有 SSH、交互终端和 SFTP 均使用相同的路由判断。
    /// </summary>
    /// <param name="token">取消密钥读取前的准备工作或后续连接。</param>
    /// <param name="probeOnly">仅探测主机指纹，不读取私钥，也不将凭据交给 SSH 客户端。</param>
    /// <returns>具有连接超时设置的 SSH 配置。</returns>
    async Task<ConnectionInfo> InfoAsync(CancellationToken token, bool probeOnly = false)
    {
        if (SynchronizationContext.Current != null)
            await Task.CompletedTask.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
        token.ThrowIfCancellationRequested();
        AuthenticationMethod auth;
        if (probeOnly)
            auth = new NoneAuthenticationMethod(t.User);
        else if (t.Key.Length > 0)
        {
            var key = new PrivateKeyFile(t.Key, t.Secret.Length == 0 ? null : t.Secret);
            resources.Add(key);
            auth = new PrivateKeyAuthenticationMethod(t.User, key);
        }
        else
            auth = new PasswordAuthenticationMethod(t.User, t.Secret);
        resources.Add(auth);
        var bridge = await SshSocketBridge.OpenAsync(t.Host, t.Port, token).ConfigureAwait(false);
        if (bridge != null)
            resources.Add(bridge);
        var info = bridge?.Connection(t, auth) ?? new ConnectionInfo(t.Host, t.Port, t.User, auth);
        info.Timeout = TimeSpan.FromSeconds(8);
        return info;
    }

    /// <summary>
    /// 建立 SSH 或 SFTP 连接，仅放行与本机可信指纹一致的主机。
    /// </summary>
    /// <param name="c">待连接的 SSH 或 SFTP 客户端。</param>
    /// <param name="token">上层传入的取消令牌。</param>
    /// <returns>跟踪操作完成、取消或失败的任务。</returns>
    async Task ConnectAsync(BaseClient c, CancellationToken token)
    {
        resources.Add(c);
        c.HostKeyReceived += (_, e) => { received = e.FingerPrintSHA256; e.CanTrust = t.Pin.Length > 0 && t.Pin == received; };
        try
        {
            // 客户端初始化和握手可能包含同步工作，不能占用 WPF 调度线程。
            if (SynchronizationContext.Current != null)
                await Task.CompletedTask.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
            token.ThrowIfCancellationRequested();
            await c.ConnectAsync(token).ConfigureAwait(false);
        }
        catch when (!token.IsCancellationRequested && received != null && received != t.Pin)
        {
            throw new InvalidOperationException(App.Format("HostKeyUnknownOrChangedVerifyFormat", received));
        }
    }

    /// <summary>
    /// 在首次握手时读取主机指纹，未确认前拒绝身份验证。
    /// </summary>
    /// <param name="token">上层传入的取消令牌。</param>
    /// <returns>服务器返回的 SHA256 主机指纹。</returns>
    public async Task<string> ProbeAsync(CancellationToken token)
    {
        try
        {
            await ConnectAsync(new SshClient(await InfoAsync(token, probeOnly: true).ConfigureAwait(false)), token).ConfigureAwait(false);
        }
        catch when (!token.IsCancellationRequested && received != null && t.Pin == "") { return received; }
        return received ?? throw new Exception(App.Translate("未读取到主机指纹"));
    }

    /// <summary>当前命令通道是否仍保持 SSH 连接。</summary>
    internal bool IsConnected => client?.IsConnected == true;

    /// <summary>为文件页建立独立的 SFTP 通道，复用当前服务器的身份验证、固定指纹和释放流程。</summary>
    /// <param name="token">用于取消密钥读取与连接的令牌。</param>
    /// <returns>由当前远程会话统一释放的已连接客户端。</returns>
    internal async Task<SftpClient> OpenSftpAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        t.RequireVerifiedConnection();
        var ftp = new SftpClient(await InfoAsync(token).ConfigureAwait(false)) { OperationTimeout = TimeSpan.FromSeconds(45) };
        await ConnectAsync(ftp, token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        if (!ftp.IsConnected)
            throw new IOException(App.Translate("SFTPDisconnected"));
        return ftp;
    }

    /// <summary>完成主机指纹验证与用户认证，只有已连接的通道才能执行命令。</summary>
    /// <param name="token">中断连接的取消令牌。</param>
    /// <returns>已通过主机验证的活动 SSH 连接。</returns>
    internal async Task<SshClient> OpenShellAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (client == null)
        {
            var session = new SshClient(await InfoAsync(token).ConfigureAwait(false));
            await ConnectAsync(session, token).ConfigureAwait(false);
            client = session;
        }
        token.ThrowIfCancellationRequested();
        if (!client.IsConnected)
            throw new IOException(App.Translate("SSHDisconnected"));
        return client;
    }

    /// <summary>
    /// 通过固定指纹的 SSH 会话执行命令，非零退出码按失败处理。
    /// </summary>
    /// <param name="command">发送至远端的命令。</param>
    /// <param name="ct">用于中止当前异步操作的令牌。</param>
    /// <param name="timeout">命令超时秒数。</param>
    /// <returns>异步执行完成后的结果文本。</returns>
    /// <param name="admin">是否经 SSH 标准输入传递一次会话授权。</param>
    public Task<string> RunAsync(string command, CancellationToken ct, int timeout = 25, bool admin = false) =>
        RunCommandAsync(command, ct, timeout, admin, null);

    /// <summary>共用 SSH 命令和授权通道。只有依赖安装实时消费输出，其余命令保留原有整段结果协议。</summary>
    /// <param name="command">已准备好的 SSH 命令。</param>
    /// <param name="ct">请求中止远程命令的令牌。</param>
    /// <param name="timeout">命令超时秒数。</param>
    /// <param name="admin">是否通过独立标准输入发送授权。</param>
    /// <param name="installProgress">接收安装阶段的回调，普通命令留空。</param>
    /// <returns>普通命令的完整输出或流式安装的末尾诊断。</returns>
    async Task<string> RunCommandAsync(string command, CancellationToken ct, int timeout, bool admin, Action<string>? installProgress)
    {
        try
        {
            return await ExecuteAsync(command, ct, timeout, admin, installProgress).ConfigureAwait(false);
        }
        catch (Renci.SshNet.Common.SshOperationTimeoutException)
        {
            // SSH.NET 的原异常会带上完整命令和内嵌脚本。命令可能已经执行，禁止隐式重放。
            ct.ThrowIfCancellationRequested();
            throw new TimeoutException(App.Format("SSHCommandTimedOutAfterSFormat", timeout));
        }
    }

    /// <summary>在已固定主机指纹的会话中执行一次远程命令，保留标准输出、错误和退出状态。</summary>
    /// <param name="command">待执行的远程命令。</param>
    /// <param name="ct">请求取消命令的令牌。</param>
    /// <param name="timeout">命令超时秒数。</param>
    /// <param name="admin">是否通过标准输入传递授权。</param>
    /// <param name="installProgress">安装进度回调，普通命令留空。</param>
    /// <returns>完整输出或流式安装的诊断尾部。</returns>
    async Task<string> ExecuteAsync(string command, CancellationToken ct, int timeout, bool admin, Action<string>? installProgress)
    {
        // 复用连接时 OpenShellAsync 会同步完成，仍需在后台创建、执行和释放命令通道。
        if (SynchronizationContext.Current != null)
            await Task.CompletedTask.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
        var session = await OpenShellAsync(ct).ConfigureAwait(false);
        using var cmd = session.CreateCommand(command);
        cmd.CommandTimeout = TimeSpan.FromSeconds(timeout);
        var password = t.SudoPassword != "" ? t.SudoPassword : t.Key == "" ? t.Secret : "";
        if (admin && password.IndexOfAny(['\r', '\n', '\0']) >= 0)
            throw new InvalidDataException(App.Translate("InvalidSudoPasswordFormat"));
        var execution = cmd.ExecuteAsync(ct);
        if (admin)
        {
            using var input = cmd.CreateInputStream();
            byte[] bytes = Encoding.UTF8.GetBytes(password + "\n");
            try
            {
                await input.WriteAsync(bytes, ct).ConfigureAwait(false);
            }
            finally { Array.Clear(bytes); }
        }
        string output, error;
        if (installProgress == null)
        {
            await execution.ConfigureAwait(false);
            output = cmd.Result.Trim();
            error = cmd.ExitStatus == 0 ? "" : cmd.Error.Trim();
        }
        else
        {
            (output, error) = await RuntimeInstallOutput.FollowAsync(execution, cmd.OutputStream, cmd.ExtendedOutputStream,
                installProgress, ct).ConfigureAwait(false);
            if (password.Length > 0)
            {
                output = output.Replace(password, "***", StringComparison.Ordinal);
                error = error.Replace(password, "***", StringComparison.Ordinal);
            }
        }
        if (cmd.ExitStatus is null)
            throw new IOException(App.Translate("NoExitStatusReceivedSSHChannel"));
        if (cmd.ExitStatus != 0)
            throw new Exception(App.Format("RemoteExitFormat", cmd.ExitStatus, error, output));
        return output;
    }

    /// <summary>
    /// 读取嵌入的 Bash 脚本，统一换行并封装为远端命令。
    /// </summary>
    /// <param name="name">内嵌脚本名，不包含扩展名。</param>
    /// <param name="prefix">已校验的脚本变量定义。</param>
    /// <returns>处理后的文本。</returns>
    public static string Script(string name, string prefix = "")
    {
        using var reader = new StreamReader(typeof(Remote).Assembly.GetManifestResourceStream("Snet.Deploy." + name + ".sh")!);
        var bytes = Encoding.UTF8.GetBytes(prefix + reader.ReadToEnd().Replace("\r", ""));
        if (name != "deploy")
            return "bash -c \"$(echo " + Convert.ToBase64String(bytes) + " | base64 -d)\"";
        // 部署脚本与用户参数可能超过单个 SSH 通道请求的容量。解压失败时不能执行半截脚本。
        using var buffer = new MemoryStream();
        using (var gzip = new GZipStream(buffer, CompressionLevel.Fastest, true))
            gzip.Write(bytes);
        return "bash -c 'set -o pipefail; script=$(echo " + Convert.ToBase64String(buffer.ToArray()) +
            " | base64 -d | gzip -dc) && exec bash -c \"$script\"'";
    }

    /// <summary>部署与服务操作共用的归属字段，须先通过目标校验。</summary>
    /// <param name="target">当前步骤显式绑定的部署包和主机。</param>
    /// <returns>带有用户、目录、服务名和 systemd 范围的 Bash 变量。</returns>
    internal static string ServiceVariables(Target target) =>
        $"user='{target.User}'\nbase='{target.Folder}'\nservice='{target.Service}'\nscope={(target.UserService ? "user" : "system")}\n";

    /// <summary>
    /// 仅允许预检、部署及回滚操作，校验参数后执行内嵌脚本。
    /// </summary>
    /// <param name="action">预检、部署或回滚标识。</param>
    /// <param name="id">当前操作的无分隔符 GUID。</param>
    /// <param name="ct">用于中止当前异步操作的令牌。</param>
    /// <param name="version">发布包版本。</param>
    /// <returns>异步执行完成后的结果文本。</returns>
    public Task<string> ApplyAsync(string action, string id, CancellationToken ct, string version = "") =>
        ApplyAsync(action, id, ct, false, version);

    /// <summary>准备部署脚本变量，允许显式选择是否回滚服务配置。</summary>
    /// <param name="action">预检、部署或回滚标识。</param>
    /// <param name="id">当前操作的无分隔符 GUID。</param>
    /// <param name="ct">中止远端操作的取消令牌。</param>
    /// <param name="restoreConfiguration">回滚时一并还原上一版服务单元、自启设置和健康检查地址。</param>
    /// <param name="version">发布包版本。</param>
    /// <param name="expectedHead">部署预检时记录的服务版本凭证，空标识表示当时没有凭证。</param>
    /// <returns>远端脚本的执行结果。</returns>
    internal Task<string> ApplyAsync(string action, string id, CancellationToken ct, bool restoreConfiguration, string version = "", Guid? expectedHead = null)
    {
        var vars = DeploymentVariables(action, id, restoreConfiguration, version);
        if (action == "deploy" && expectedHead is { } head)
            vars += "expectedHead=" + (head == Guid.Empty ? "-" : head.ToString("N")) + "\n";
        // 大体积现场文件的复制可能超过原来的四分钟，仍响应用户取消和独立的断线检测。
        return RunAsync(Script("deploy", vars + AdminPrefix()), ct, action == "deploy" ? 3600 : 240, !t.UserService);
    }

    /// <summary>校验部署参数并生成脚本变量，预检和手动回滚始终关闭备份清理。</summary>
    /// <param name="action">预检、部署或回滚标识。</param>
    /// <param name="id">当前操作的无分隔符 GUID。</param>
    /// <param name="restoreConfiguration">回滚时是否一并还原服务配置。</param>
    /// <param name="version">本次发布包的版本号。</param>
    /// <returns>不含凭据的 Bash 变量赋值文本。</returns>
    internal string DeploymentVariables(string action, string id, bool restoreConfiguration, string version)
    {
        t.Validate();
        if (restoreConfiguration && action != "rollback" || version != "" && !Target.ValidVersion(version)
            || action is not ("check" or "deploy" or "rollback") || !Guid.TryParseExact(id, "N", out _))
            throw new InvalidDataException();
        int backupLimit = action == "deploy" ? BackupRetentionLimit : 0;
        return $"runtime='{t.DotnetPath}'\nargs='{t.Arguments}'\nlisten='{t.ListenUrl}'\nenvironment='{t.EnvironmentLines}'\n" +
            $"description='{t.UnitDescription}'\nrestartSec={t.RestartSeconds}\nrestart={t.RestartPolicy}\npreserve={(t.PreserveProduction ? 1 : 0)}\nversion='{version}'\n" +
            ServiceVariables(t) + $"entry='{t.Entry}'\nnet={t.Net}\n" +
            $"machine={(t.Arch == "x64" ? "x86_64" : "aarch64")}\nhealth='{t.HealthUrl}'\nenable={(t.Enable ? "enable" : "disable")}\n" +
            $"backupLimit={backupLimit}\nrestoreConfiguration={(restoreConfiguration ? 1 : 0)}\naction={action}\nid={id}\narchive='/tmp/snet-{id}.zip'\n";
    }

    /// <summary>检测 SSH 非交互环境及 Ubuntu 常见安装目录，优先完整的 Web 运行时。</summary>
    /// <param name="token">中断远程探测的取消令牌。</param>
    /// <returns>当前架构上的 .NET 和部署工具可用性。</returns>
    public async Task<RuntimeCheck> DetectAsync(CancellationToken token)
    {
        t.Validate();
        var result = await RunAsync(Script("runtime", $"net={t.Net}\n"), token);
        var fields = result.Split(' ');
        if (fields.Length != 5 || fields[3] is not ("ok" or "missing") || fields[4] is not ("ok" or "missing") || fields[0] is not ("x64" or "arm64") || fields[2] is not ("core" or "web"))
            throw new InvalidDataException(App.Translate("无法识别远端架构或运行环境"));
        var checkedTarget = t with { Arch = fields[0], DotnetPath = fields[1] == "-" ? "" : fields[1] };
        checkedTarget.Validate();
        t.Arch = checkedTarget.Arch;
        t.DotnetPath = checkedTarget.DotnetPath;
        return new RuntimeCheck(t.DotnetPath != "", fields[2] == "web", fields[3] == "ok", fields[4] == "ok");
    }

    /// <summary>仅由已确认的安装操作调用，通过官方脚本安装 SDK，通过 APT 安装系统工具。</summary>
    /// <param name="found">本次远端探测结果。</param>
    /// <param name="web">是否同时需要 ASP.NET Core 运行时。</param>
    /// <param name="token">中断安装的取消令牌。</param>
    /// <returns>安装脚本返回的诊断文本。</returns>
    public Task<string> InstallRuntimeAsync(RuntimeCheck found, bool web, CancellationToken token) =>
        InstallRuntimeAsync(found, web, token, null);

    /// <summary>执行已确认的安装，按阶段报告进度，不把安装脚本退出视为运行时验证成功。</summary>
    /// <param name="found">安装前检测出的依赖。</param>
    /// <param name="web">是否需要 ASP.NET Core。</param>
    /// <param name="token">控制远程命令取消的令牌。</param>
    /// <param name="progress">接收已识别阶段的后台回调，留空使用原始输出模式。</param>
    /// <returns>安装命令的输出或诊断尾部。</returns>
    internal Task<string> InstallRuntimeAsync(RuntimeCheck found, bool web, CancellationToken token, Action<string>? progress)
    {
        t.Validate();
        return RunCommandAsync(Script("install", $"requested='{found.Missing(t.Net, web)}'\n" + AdminPrefix(true)), token, 600, true, progress);
    }

    /// <summary>提供无凭据的授权函数，sudo 不读命令行密码、不缓存授权。</summary>
    /// <param name="requireSudo">即使部署用户级服务也需要系统安装权限。</param>
    /// <returns>仅从 SSH 标准输入读取授权信息的脚本前缀。</returns>
    internal string AdminPrefix(bool requireSudo = false)
    {
        if (t.UserService && !requireSudo)
            return "";
        using var reader = new StreamReader(typeof(Remote).Assembly.GetManifestResourceStream("Snet.Deploy.elevate.sh")!);
        return reader.ReadToEnd().Replace("\r", "") + "\n";
    }

    /// <summary>服务变更与部署复用远端归属检查和互斥锁，防止误操作同名服务。</summary>
    /// <param name="action">允许的 systemd 服务操作。</param>
    /// <param name="token">中断操作的取消令牌。</param>
    /// <returns>远端命令输出。</returns>
    public Task<string> ManageAsync(string action, CancellationToken token)
    {
        t.Validate();
        if (action is not ("daemon-reload" or "start" or "stop" or "restart" or "reload" or "enable" or "disable"))
            throw new InvalidDataException();
        string vars = ServiceVariables(t) + $"action=manage\ncommand={action}\n";
        return RunAsync(Script("deploy", vars + AdminPrefix()), token, admin: !t.UserService);
    }

    /// <summary>从依赖清单的入口库键读取版本，无法确定时保留独立发布编号。</summary>
    /// <param name="zip">待上传的发布包路径。</param>
    /// <param name="entry">入口 DLL 文件名。</param>
    /// <returns>包内的发布版本，无法识别时返回空字符串。</returns>
    internal static string PackageVersion(string zip, string entry)
    {
        using var archive = System.IO.Compression.ZipFile.OpenRead(zip);
        var manifest = archive.GetEntry(Path.ChangeExtension(entry, ".deps.json"));
        if (manifest == null || manifest.Length > 8388608)
            return "";
        using var stream = manifest.Open();
        using var doc = System.Text.Json.JsonDocument.Parse(stream);
        var name = Path.GetFileNameWithoutExtension(entry);
        if (doc.RootElement.TryGetProperty("libraries", out var libraries))
            foreach (var library in libraries.EnumerateObject())
                if (library.Name.StartsWith(name + "/", StringComparison.OrdinalIgnoreCase) &&
                    Target.ValidVersion(library.Name[(name.Length + 1)..]))
                    return library.Name[(name.Length + 1)..];
        return "";
    }

    /// <summary>
    /// 将 ZIP 上传至远端临时文件，完成部署后尝试清理暂存文件。
    /// </summary>
    /// <param name="zip">通过校验的本地压缩包路径。</param>
    /// <param name="log">进度日志回调。</param>
    /// <param name="token">上层传入的取消令牌。</param>
    /// <returns>异步执行完成后的结果文本。</returns>
    /// <param name="uploaded">上传成功后通知界面进入服务安装阶段。</param>
    public Task<string> UploadAsync(string zip, Action<string> log, CancellationToken token, Action? uploaded = null) =>
        UploadAsync(zip, log, token, uploaded, Guid.NewGuid().ToString("N"), DeploymentMode.Full);

    /// <summary>只读比较已绑定服务的当前版本和本地完整包，不创建远程临时文件。</summary>
    /// <param name="zip">本次构建的发布包。</param>
    /// <param name="token">取消查询或本地比较的令牌。</param>
    /// <returns>按文件列出的差异和预计传输量。</returns>
    internal Task<DeploymentDiff> PreviewAsync(string zip, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        t.Validate();
        return DeploymentDelta.CompareAsync(zip, t, InspectAsync, token);
    }

    /// <summary>通过标准输入发送受限大小的文件清单，避免长目录列表超出 SSH 命令长度限制。</summary>
    /// <param name="request">本地 ZIP 的相对路径和长度，不含正文或凭据。</param>
    /// <param name="token">取消网络读写和远端摘要计算的令牌。</param>
    /// <returns>当前版本的只读文件清单。</returns>
    async Task<string> InspectAsync(byte[] request, CancellationToken token)
    {
        var session = await OpenShellAsync(token).ConfigureAwait(false);
        string variables = ServiceVariables(t) + $"preserve={(t.PreserveProduction ? 1 : 0)}\noperation=inspect\narchive=''\ndigest=''\n";
        using var command = session.CreateCommand(Script("delta", variables));
        command.CommandTimeout = TimeSpan.FromHours(1);
        try
        {
            var execution = command.ExecuteAsync(token);
            using (var input = command.CreateInputStream())
            {
                await input.WriteAsync(request, token).ConfigureAwait(false);
                await input.WriteAsync("\n"u8.ToArray(), token).ConfigureAwait(false);
            }
            await execution.ConfigureAwait(false);
            if (command.ExitStatus != 0)
                throw new InvalidOperationException(App.Translate("DeltaInvalid"));
            return command.Result;
        }
        catch (Renci.SshNet.Common.SshOperationTimeoutException)
        {
            token.ThrowIfCancellationRequested();
            throw new TimeoutException(App.Format("SSHCommandTimedOutAfterSFormat", 3600));
        }
    }

    /// <summary>自动模式按预计收益筛选并复核实际包长。强制增量模式始终生成独立的还原清单。</summary>
    /// <param name="zip">本次上传锁定的完整 ZIP。</param>
    /// <param name="mode">用户选择的传输策略。</param>
    /// <param name="log">上传阶段的日志回调。</param>
    /// <param name="token">取消比较、压缩和文件写入的令牌。</param>
    /// <param name="hashes">发布单计算包指纹时已核实的逐文件摘要。</param>
    /// <returns>需要上传的临时流和清单摘要，使用全量时两项均为空。</returns>
    async Task<(FileStream? File, string? Digest)> PrepareDeltaAsync(string zip, DeploymentMode mode,
        Action<string> log, CancellationToken token, IReadOnlyDictionary<string, string>? hashes)
    {
        if (mode == DeploymentMode.Full)
            return default;
        log(App.Translate("DeltaInspect"));
        DeploymentDiff diff;
        try { diff = await DeploymentDelta.CompareAsync(zip, t, InspectAsync, token, hashes); }
        catch (InvalidOperationException error) when (mode == DeploymentMode.Auto && !token.IsCancellationRequested)
        {
            // 例如只有旧式单行归属标识的目录，交回原有部署脚本执行严格归属检查。
            log(error.Message);
            log(App.Translate("DeltaFull"));
            return default;
        }
        log(diff.Summary);
        if (mode == DeploymentMode.Auto && diff.SavedBytes == 0)
        {
            log(App.Translate("DeltaFull"));
            return default;
        }
        log(App.Translate("DeltaPack"));
        var file = await Task.Run(() => new FileStream(Path.Combine(Path.GetTempPath(), $"snet-{Guid.NewGuid():N}.delta"),
            FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 128 * 1024,
            FileOptions.Asynchronous | FileOptions.DeleteOnClose | FileOptions.SequentialScan), token);
        try
        {
            var digest = await DeploymentDelta.PackAsync(zip, diff, file, token, hashes);
            token.ThrowIfCancellationRequested();
            if (mode == DeploymentMode.Auto && file.Length >= diff.FullBytes)
            {
                await file.DisposeAsync();
                log(App.Translate("DeltaFull"));
                return default;
            }
            file.Position = 0;
            log(App.Format("DeltaTransferFormat", file.Length, Math.Max(0, diff.FullBytes - file.Length)));
            return (file, digest);
        }
        catch
        {
            await file.DisposeAsync();
            throw;
        }
    }

    /// <summary>上传完整包或增量包，远端完成重建与校验后才允许执行原有部署脚本。</summary>
    /// <param name="zip">通过校验的本地完整发布包。</param>
    /// <param name="log">当前程序的上传与部署日志回调。</param>
    /// <param name="token">取消文件传输、还原和部署的令牌。</param>
    /// <param name="uploaded">完整部署包已就绪时通知调用方。</param>
    /// <param name="id">与本次任务的恢复凭证一致的 32 位十六进制标识。</param>
    /// <param name="mode">本次任务的传输策略。</param>
    /// <param name="hashes">可选的共享构建摘要，避免对相同 ZIP 逐台重复解压。</param>
    /// <param name="expectedHead">服务加锁后再次核对的发布凭证，防止覆盖传输期间其他人提交的版本。</param>
    /// <returns>原有部署流程返回的结果。</returns>
    internal async Task<string> UploadAsync(string zip, Action<string> log, CancellationToken token, Action? uploaded,
        string id, DeploymentMode mode, IReadOnlyDictionary<string, string>? hashes = null, Guid? expectedHead = null)
    {
        token.ThrowIfCancellationRequested();
        if (id is not { Length: 32 } || !Guid.TryParseExact(id, "N", out _) || !Enum.IsDefined(mode))
            throw new InvalidDataException(App.Translate("DeltaInvalid"));
        t.Validate();
        // 比较、增量打包、全量回退和版本读取必须使用同一份本地文件。
        await using var full = await Task.Run(() => new FileStream(zip, FileMode.Open, FileAccess.Read, FileShare.Read,
            128 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan), token);
        FileStream? delta;
        string? digest;
        try { (delta, digest) = await PrepareDeltaAsync(zip, mode, log, token, hashes); }
        catch (IOException error) when (mode == DeploymentMode.Auto && !token.IsCancellationRequested &&
            (error.HResult & 0xffff) is 0x27 or 0x70)
        {
            // Windows 临时目录空间不足。尚未创建远端暂存文件，可以无损改用原包。
            log(App.Translate("DeltaFull"));
            (delta, digest) = (null, null);
        }
        await using var temporary = delta;
        string path = $"/tmp/snet-{id}.zip";
        var ftp = new SftpClient(await InfoAsync(token)) { OperationTimeout = TimeSpan.FromSeconds(45) };
        await ConnectAsync(ftp, token);
        await RunAsync($"umask 077; python3 -I -c 'import sys; open(sys.argv[1], \"xb\").close()' {path}", token);
        bool uploading = true;
        try
        {
            // 仅进度和阶段通知回到调用线程。上传与本地大文件访问独立于界面。
            log(App.Translate("StartingUpload0"));
            IProgress<string> progress = new Progress<string>(message =>
            {
                if (uploading && !token.IsCancellationRequested)
                    log(message);
            });
            var replies = new UploadProgress();
            TrackUpload?.Invoke(replies);
            var summary = await SendPackageAsync(ftp, delta ?? full, path, progress, replies, token);
            uploading = false;
            if (delta != null)
                await delta.DisposeAsync();
            token.ThrowIfCancellationRequested();
            log(summary);
            if (digest != null)
            {
                log(App.Translate("DeltaRestore"));
                string variables = ServiceVariables(t) + $"preserve={(t.PreserveProduction ? 1 : 0)}\n" +
                    $"operation=restore\narchive='{path}'\ndigest='{digest}'\n";
                string restored;
                try { restored = await RunAsync(Script("delta", variables), token, 3600); }
                catch (Exception error) when (error is not OperationCanceledException && !token.IsCancellationRequested)
                {
                    throw new InvalidDataException(App.Translate("DeltaFailed") + " " + error.Message, error);
                }
                if (restored != "SNET_DELTA_READY")
                    throw new InvalidDataException(App.Translate("DeltaFailed"));
            }
            token.ThrowIfCancellationRequested();
            uploaded?.Invoke();
            log(App.Translate("CheckingPackageStoppingServiceRetainLocal"));
            var version = t.ReleaseVersion != "" ? t.ReleaseVersion : await Task.Run(() => PackageVersion(zip, t.Entry), token);
            var application = ApplyAsync("deploy", id, token, false, version, expectedHead);
            using var ticker = new PeriodicTimer(TimeSpan.FromSeconds(15));
            var elapsed = System.Diagnostics.Stopwatch.StartNew();
            while (!application.IsCompleted && !token.IsCancellationRequested)
            {
                var tick = ticker.WaitForNextTickAsync().AsTask();
                if (await Task.WhenAny(application, tick) == application || token.IsCancellationRequested)
                    break;
                log(App.Format("WaitingForDeploymentFormat", elapsed.Elapsed.TotalSeconds));
            }
            return await application;
        }
        finally
        {
            uploading = false;
            try { await Task.Run(() => ftp.DeleteFileAsync(path, CancellationToken.None)); }
            catch { log(App.Format("CheckTemporaryFileFormat", path)); }
        }
    }

    /// <summary>在后台传输调用方持有的完整包或临时增量包，并限制进度通知频率。</summary>
    /// <param name="ftp">本次部署独享的 SFTP 客户端。</param>
    /// <param name="file">已定位到起始位置的上传流。</param>
    /// <param name="path">本次部署的远程暂存路径。</param>
    /// <param name="progress">调用方提供的限频进度通知。</param>
    /// <param name="replies">本包独享的远端写入应答记录。</param>
    /// <param name="token">中断传输的取消令牌。</param>
    /// <returns>已传输字节数、耗时和平均速度摘要。</returns>
    static async Task<string> SendPackageAsync(SftpClient ftp, Stream file, string path, IProgress<string> progress,
        UploadProgress replies, CancellationToken token)
    {
        if (SynchronizationContext.Current != null)
            await Task.CompletedTask.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
        token.ThrowIfCancellationRequested();
        var timer = System.Diagnostics.Stopwatch.StartNew();
        long length = file.Length;
        replies.Begin(length);
        var upload = ftp.UploadFileAsync(file, path, replies, token);
        while (!upload.IsCompleted)
        {
            await Task.WhenAny(upload, Task.Delay(3000, token)).ConfigureAwait(false);
            if (upload.IsCompleted || token.IsCancellationRequested)
                break;
            progress.Report(DeploymentLog.Uploading(replies.Bytes, length, timer.Elapsed.TotalSeconds));
        }
        await upload.ConfigureAwait(false);
        timer.Stop();
        return DeploymentLog.Uploaded(length, timer.Elapsed.TotalSeconds);
    }

    /// <summary>
    /// 按逆序关闭通道和凭据，即使网络已中断也继续释放其余资源。
    /// </summary>
    public void Dispose()
    {
        for (int index = resources.Count - 1; index >= 0; index--)
        {
            try { resources[index].Dispose(); }
            catch (Exception error) when (error is Renci.SshNet.Common.SshException or
                IOException or System.Net.Sockets.SocketException or ObjectDisposedException) { }
        }
        resources.Clear();
    }

    /// <summary>在后台关闭 SSH.NET 的同步连接，避免退出页面或结束操作时阻塞界面。</summary>
    /// <returns>当前会话的连接与凭据已释放的任务。</returns>
    public ValueTask DisposeAsync() => resources.Count == 0 ? ValueTask.CompletedTask : new(Task.Run(Dispose));
}
