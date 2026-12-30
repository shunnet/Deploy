using System.Security.Cryptography;
using Snet.Utility;
using System.Text.Json;

namespace Snet.Deploy;

/// <summary>
/// 区分本机信任信息和跨设备交换数据，负责读写服务器配置。
/// </summary>
public static class Config
{
    /// <summary>程序根目录下的配置目录，与 WpfMUI 的主题及语言设置共用。</summary>
    public static readonly string Root = Path.Combine(AppContext.BaseDirectory, "config");
    /// <summary>本机配置文件的绝对路径，独立于导出文件。</summary>
    public static readonly string FileName = Path.Combine(Root, "servers.json");
    static readonly JsonSerializerOptions options = new() { WriteIndented = true };
    static readonly WorkspaceStore store = new(FileName);

    /// <summary>
    /// 导出不含私钥路径、密码及信任信息的 JSON 列表。
    /// </summary>
    /// <param name="list">需要序列化的服务器集合。</param>
    /// <returns>处理后的文本。</returns>
    public static string Export(IEnumerable<Target> list) => list.ToJson(options);

    /// <summary>
    /// 解析服务器交换文件并检查记录数量。
    /// </summary>
    /// <param name="json">待导入的服务器 JSON 数组。</param>
    /// <returns>反序列化的服务器列表。</returns>
    public static List<Target> Parse(string json)
    {
        var list = json.ToJsonEntity<List<Target>>() ?? throw new InvalidDataException(Translate("列表为空", "Empty list"));
        if (list.Count is 0 or > 1000 || list.Any(t => t == null))
            throw new InvalidDataException(Translate("仅支持 1 到 1000 条服务器记录", "Expected 1–1000 servers"));
        return list;
    }

    /// <summary>
    /// 读取本机目标列表和信任信息，首次启动返回空列表。
    /// </summary>
    /// <returns>反序列化的服务器列表。</returns>
    public static List<Target> Load() => LoadWorkspace().Servers;

    /// <summary>优先加载程序目录的配置，仅在首次使用时读取旧版用户目录。</summary>
    /// <returns>本机工作区。</returns>
    public static PortableWorkspace LoadWorkspace()
    {
        var legacyRoot = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return store.Load(string.IsNullOrEmpty(legacyRoot) ? null : Path.Combine(legacyRoot, "Snet.Deploy", "servers.json"));
    }

    /// <summary>校验旧配置后原样迁移，保留加密凭据、旧文件及已有的目标备份。</summary>
    /// <param name="destination">程序配置文件的绝对路径。</param>
    /// <param name="legacy">旧版本配置路径，无法定位用户目录时为空。</param>
    /// <returns>当前有效配置或首次启动的空清单。</returns>
    internal static PortableWorkspace LoadOrMigrate(string destination, string? legacy)
    {
        if (File.Exists(destination))
            return DeserializeWorkspace(File.ReadAllText(destination));
        if (File.Exists(destination + ".bak"))
            throw new InvalidDataException(Translate("主配置缺失，请检查备份：", "Missing configuration. Check backup: ") + destination + ".bak");
        if (legacy == null || !File.Exists(legacy))
            return new([], []);

        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        var temporary = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.Copy(legacy, temporary);
            var workspace = DeserializeWorkspace(File.ReadAllText(temporary));
            File.Move(temporary, destination);
            if (File.Exists(legacy + ".bak") && !File.Exists(destination + ".bak"))
                File.Copy(legacy + ".bak", destination + ".bak");
            return workspace;
        }
        catch (JsonException error)
        {
            throw new InvalidDataException(Translate("旧配置格式无效，未迁移：", "Invalid legacy configuration, migration skipped: ") + legacy, error);
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    /// <summary>恢复本机包和服务器，旧版无包清单时自动补全。</summary>
    /// <param name="text">本机配置文本。</param>
    /// <returns>包含已恢复凭据与部署包关联的工作区。</returns>
    public static PortableWorkspace DeserializeWorkspace(string text)
    {
        bool legacy = text.TrimStart().StartsWith('[');
        var data = legacy ? new LocalWorkspace([], text.ToJsonEntity<List<LocalTarget>>()!)
            : text.ToJsonEntity<LocalWorkspace>() ?? throw new InvalidDataException();
        if (data.Servers == null || data.Packages == null || data.Servers.Any(s => s?.Server?.PackageOverrides == null
            || legacy && !s.Server.PackageOverrides.IsEmpty)
            || data.Packages.Any(p => p?.Settings?.PackageOverrides is not { IsEmpty: true } || string.IsNullOrWhiteSpace(p.Name)))
            throw new InvalidDataException(Translate("本机配置缺少有效的服务器或部署包。", "Invalid local servers or packages."));
        var servers = data.Servers.Select(Restore).ToList();
        foreach (var server in servers)
            ServerGroups.Validate(server);
        if (legacy)
        {
            foreach (var server in servers)
                server.PackageIds = [];
            PackageCatalog.Migrate(servers, data.Packages);
        }
        return new(data.Packages, legacy ? servers : PackageCatalog.Materialize(servers, data.Packages))
        {
            Groups = ServerGroups.ValidateDirectory(data.Groups)
        };
    }

    /// <summary>仅解析和重建交换标识，单行的校验错误交给导入审核界面。</summary>
    /// <param name="text">交换清单或旧版服务器数组。</param>
    /// <returns>未授予主机信任的候选工作区。</returns>
    public static PortableWorkspace ParseWorkspace(string text) => ImportManifest.Parse(text);

    /// <summary>导出包含独立包和绑定关系的可移植清单。</summary>
    /// <param name="data">待交换的包和服务器。</param>
    /// <returns>不含可信主机指纹、私钥路径和凭据的 JSON。</returns>
    public static string ExportWorkspace(PortableWorkspace data) => data.ToJson(options);

    /// <summary>判断导出清单是否包含需用户检查的明文启动字段。</summary>
    /// <param name="data">即将导出的快照。</param>
    /// <returns>共享包、服务器及非当前包的专属配置中任一项带有环境变量或参数时为真。</returns>
    internal static bool HasStartupValues(PortableWorkspace data) => data.Packages.Select(p => p.Settings).Concat(data.Servers)
        .Any(target => !string.IsNullOrEmpty(target.EnvironmentLines) || !string.IsNullOrEmpty(target.Arguments) ||
            target.PackageOverrides.Values.Any(value => !string.IsNullOrEmpty(value.EnvironmentLines) || !string.IsNullOrEmpty(value.Arguments)));

    /// <summary>在后台输出交换文件，取消或失败时保留原件，禁止覆盖本机配置及备份。</summary>
    /// <param name="file">用户选择的导出路径。</param>
    /// <param name="data">确认过的工作区快照。</param>
    /// <param name="token">提交替换前可取消。</param>
    /// <returns>文件完整写入后的任务。</returns>
    internal static async Task WriteExportAsync(string file, PortableWorkspace data, CancellationToken token)
    {
        // 文件对话框允许网络路径，创建、替换和清理临时文件也可能等待磁盘。
        await Task.CompletedTask.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
        token.ThrowIfCancellationRequested();
        var destination = Path.GetFullPath(file);
        if (destination.StartsWith(Path.GetFullPath(Root) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new IOException(Translate("请导出到程序 config 目录以外的位置。", "Export outside the application config directory."));
        var temporary = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, true))
                await JsonSerializer.SerializeAsync(output, data, options, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            File.Move(temporary, destination, true);
        }
        finally { File.Delete(temporary); }
    }

    /// <summary>将凭据绑定到服务器、用户名和认证方式，避免配置误配。</summary>
    /// <param name="server">登录身份和连接目标。</param>
    /// <returns>DPAPI 绑定的附加熵。</returns>
    static byte[] Identity(Target server) => JsonSerializer.SerializeToUtf8Bytes(new { server.Host, server.Port, server.User, server.Key });

    /// <summary>仅在本机记录中保存受当前 Windows 账户保护的口令。</summary>
    /// <param name="server">需要保存的目标。</param>
    /// <returns>只供本机保存的加密记录。</returns>
    public static LocalTarget Protect(Target server)
    {
        var record = new LocalTarget(server, server.Pin, server.Key, server.Approved);
        if (server.Secret == "" && server.SudoPassword == "")
            return record;
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new[] { server.Secret, server.SudoPassword });
        try
        {
            return record with
            {
                Credentials = Convert.ToBase64String(ProtectedData.Protect(bytes, Identity(server), DataProtectionScope.CurrentUser))
            };
        }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }

    /// <summary>解密本机口令，兼容不含密文的旧版服务器记录。</summary>
    /// <param name="record">本机记录。</param>
    /// <returns>绑定相同主机身份的服务器信息。</returns>
    public static Target Restore(LocalTarget record)
    {
        var server = record.Server with { Pin = record.Fingerprint, Key = record.KeyPath, Approved = record.Approved };
        if (string.IsNullOrEmpty(record.Credentials))
            return server;
        try
        {
            var bytes = ProtectedData.Unprotect(Convert.FromBase64String(record.Credentials), Identity(server), DataProtectionScope.CurrentUser);
            try
            {
                var values = JsonSerializer.Deserialize<string[]>(bytes)!;
                return server with { Secret = values[0], SudoPassword = values[1] };
            }
            finally { CryptographicOperations.ZeroMemory(bytes); }
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException)
        {
            throw new InvalidDataException(Translate("无法解密本机凭据，请使用原 Windows 账户或恢复备份。", "Cannot decrypt credentials. Use the original Windows account or restore a backup."), ex);
        }
    }

    /// <summary>
    /// 先写临时文件并备份旧配置，再替换本机服务器列表。
    /// </summary>
    /// <param name="list">需要序列化的服务器集合。</param>
    /// <param name="packages">完整部署包清单。</param>
    public static void Save(IEnumerable<Target> list, List<PackageProfile> packages) =>
        SaveAsync(list, packages, CancellationToken.None).GetAwaiter().GetResult();

    /// <summary>通过已加载的本机会话在后台加密与保存配置。</summary>
    /// <param name="list">要保存的目标快照。</param>
    /// <param name="packages">完整部署包清单。</param>
    /// <param name="token">保存取消令牌。</param>
    /// <returns>替换本机配置的任务。</returns>
    public static Task SaveAsync(IEnumerable<Target> list, List<PackageProfile> packages, CancellationToken token) =>
        store.SaveAsync(list, packages, token);

    /// <summary>分组目录与服务器记录在同一临界区保存，保证重命名和移动操作原子生效。</summary>
    /// <param name="servers">待保存的服务器记录。</param>
    /// <param name="packages">完整部署包清单。</param>
    /// <param name="groups">显式分组目录。</param>
    /// <param name="token">保存取消令牌。</param>
    /// <returns>原子替换操作。</returns>
    internal static Task SaveGroupedAsync(IEnumerable<Target> servers, List<PackageProfile> packages, ServerGroupPath[] groups, CancellationToken token) =>
        store.SaveAsync(servers, packages, token, groups);

    /// <summary>使用临时文件原子替换配置，保留上一次成功保存的数据。调用方负责文件锁。</summary>
    /// <param name="destination">本机配置路径。</param>
    /// <param name="list">要保存的目标快照。</param>
    /// <param name="packages">部署包清单。</param>
    /// <param name="token">在原子替换前取消写入。</param>
    /// <param name="groups">一并保存的分组目录，旧调用默认为空。</param>
    internal static void SaveWorkspace(string destination, IEnumerable<Target> list, List<PackageProfile> packages, CancellationToken token = default,
        ServerGroupPath[]? groups = null)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        var tmp = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            var records = new List<LocalTarget>();
            foreach (var target in list)
            {
                token.ThrowIfCancellationRequested();
                records.Add(Protect(target));
            }
            using (var output = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(output, new LocalWorkspace(packages, records) { Groups = ServerGroups.ValidateDirectory(groups ?? []) }, options);
                output.Flush(true);
            }
            token.ThrowIfCancellationRequested();
            if (File.Exists(destination))
                File.Replace(tmp, destination, destination + ".bak");
            else
                File.Move(tmp, destination);
        }
        finally
        {
            File.Delete(tmp);
        }
    }
}
