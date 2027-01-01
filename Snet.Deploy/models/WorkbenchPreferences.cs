using System.Security.Cryptography;
using System.Text.Json;

namespace Snet.Deploy;

/// <summary>工作台偏好，不含凭据、连接状态、终端输入和部署任务。</summary>
internal sealed record WorkbenchPreferences
{
    internal const int MaximumBytes = 1024 * 1024;

    /// <summary>托盘与通知设置，旧配置没有该字段时保留默认值。</summary>
    public TrayPreferences TraySettings { get; init; } = new();

    /// <summary>每个批次允许同时部署的服务器数量。</summary>
    public int ParallelLimit { get; init; } = 2;

    /// <summary>批次内有部署失败时是否暂停后续批次。</summary>
    public bool StopAfterFailure { get; init; } = true;

    /// <summary>新任务的传输模式，旧配置默认自动比较。</summary>
    public DeploymentMode TransferMode { get; init; }

    /// <summary>是否在成功部署后清理已登记的过期备份。</summary>
    public bool AutoCleanBackups { get; init; }

    /// <summary>每个服务保留的最新备份数量，关闭清理时仍保留此值。</summary>
    public int BackupRetentionCount { get; init; } = 3;

    /// <summary>选中的原始项目名，空字符串表示全部项目。</summary>
    public string Project { get; init; } = "";

    /// <summary>选中服务器的定位摘要，仅用于工作台高亮，不代表 SSH 身份。</summary>
    public string SelectedServer { get; init; } = "";

    /// <summary>每台服务器上不同于首个包的当前服务选择，恢复前必须核对关联。</summary>
    public Dictionary<string, Guid> ActivePackages { get; init; } = [];

    /// <summary>用户最后点击的详情页签，默认进入资源监控。</summary>
    public int Tab { get; init; } = 1;

    /// <summary>是否仅显示所选服务器的日志，不保存日志正文或临时暂停状态。</summary>
    public bool FilterLog { get; init; }

    /// <summary>主窗口普通状态下的宽度，零表示沿用设计尺寸。</summary>
    public double WindowWidth { get; init; }

    /// <summary>主窗口普通状态下的高度，按设备无关单位保存。</summary>
    public double WindowHeight { get; init; }

    /// <summary>上次是否最大化，最小化退出时保留此前状态。</summary>
    public bool Maximized { get; init; }

    /// <summary>用主机身份与首个包区分同一 SSH 端点的多条记录，不依赖临时会话标识。</summary>
    /// <param name="server">本机服务器记录。</param>
    /// <returns>不含明文主机、账户、口令或路径的定位键。</returns>
    internal static string ServerKey(Target server)
    {
        var identity = new { server.Project, server.Name, server.Host, server.Port, server.User, First = server.PackageIds.FirstOrDefault() };
        return Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(identity)));
    }

    /// <summary>检查发布策略、页签及定位键，损坏时不默认开启清理。</summary>
    internal void Validate()
    {
        if (!Enum.IsDefined(TransferMode) || ParallelLimit is < 1 or > 12 || BackupRetentionCount is < 1 or > Remote.MaximumBackupRetention ||
            Tab is < 0 or > 6 || TraySettings == null || Project == null || SelectedServer == null ||
            !double.IsFinite(WindowWidth) || !double.IsFinite(WindowHeight) || WindowWidth < 0 || WindowHeight < 0 ||
            SelectedServer.Length != 0 && !ValidKey(SelectedServer) ||
            ActivePackages == null || ActivePackages.Any(pair => !ValidKey(pair.Key) || pair.Value == Guid.Empty))
            throw Invalid();
    }

    /// <summary>检查服务器摘要是否为完整十六进制字符串。</summary>
    /// <param name="key">读取的服务器定位键。</param>
    /// <returns>摘要长度和字符均合法时返回真。</returns>
    static bool ValidKey(string key) => key.Length == 64 && key.All(char.IsAsciiHexDigit);

    /// <summary>统一构造偏好损坏错误，不把文件内容带入日志。</summary>
    /// <returns>供工作台和配置恢复共同处理的异常。</returns>
    static InvalidDataException Invalid() => new(App.Translate("InvalidWorkspacePreferences"));

    /// <summary>按已关联的部署包重新绑定服务，找不到旧目标时不改变工作区的默认选择。</summary>
    /// <param name="servers">已通过本机配置校验的服务器列表。</param>
    /// <param name="packages">已通过本机配置校验的共享部署包。</param>
    /// <returns>原服务器仍然存在时返回对应的最新实例。</returns>
    internal Target? RestoreSelection(List<Target> servers, List<PackageProfile> packages)
    {
        if (SelectedServer.Length == 0 && ActivePackages.Count == 0)
            return null;
        var profiles = ActivePackages.Count == 0 ? null : packages.ToDictionary(item => item.Id);
        Target? current = null;
        for (int index = 0; index < servers.Count; index++)
        {
            var server = servers[index];
            string key = ServerKey(server);
            if (profiles != null && ActivePackages.TryGetValue(key, out var id) && server.PackageIds.Contains(id) &&
                profiles.TryGetValue(id, out var profile))
                servers[index] = profile.Bind(server);
            if (key == SelectedServer)
                current = servers[index];
        }
        return current;
    }

    /// <summary>仅从本机固定路径或隔离备份目录读取偏好，首次启动使用安全默认值。</summary>
    /// <param name="file">偏好文件完整路径。</param>
    /// <param name="token">取消读取的令牌。</param>
    /// <returns>已校验的独立配置。</returns>
    internal static async Task<WorkbenchPreferences> LoadAsync(string file, CancellationToken token)
    {
        await Task.CompletedTask.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
        token.ThrowIfCancellationRequested();
        if (!File.Exists(file))
            return new();
        await using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 4096, true);
        if (stream.Length is 0 or > MaximumBytes)
            throw Invalid();
        var preferences = await JsonSerializer.DeserializeAsync<WorkbenchPreferences>(stream, cancellationToken: token)
            .ConfigureAwait(false) ?? throw Invalid();
        preferences.Validate();
        return preferences;
    }

    /// <summary>后台校验并写入同目录临时文件，成功后原子替换，取消时保留旧偏好。</summary>
    /// <param name="file">偏好文件完整路径。</param>
    /// <param name="token">提交前可取消。</param>
    /// <returns>写入和替换完成的任务。</returns>
    internal async Task SaveAsync(string file, CancellationToken token)
    {
        await Task.CompletedTask.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
        token.ThrowIfCancellationRequested();
        Validate();
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        string temporary = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, true))
            {
                await JsonSerializer.SerializeAsync(output, this, cancellationToken: token).ConfigureAwait(false);
                if (output.Length > MaximumBytes)
                    throw Invalid();
            }
            token.ThrowIfCancellationRequested();
            File.Move(temporary, file, true);
        }
        finally { File.Delete(temporary); }
    }
}
