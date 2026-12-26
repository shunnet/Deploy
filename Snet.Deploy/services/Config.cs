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
    public static PortableWorkspace LoadWorkspace()
    {
        if (File.Exists(FileName))
            return DeserializeWorkspace(File.ReadAllText(FileName));

        var legacyRoot = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return LoadOrMigrate(FileName, string.IsNullOrEmpty(legacyRoot) ? null : Path.Combine(legacyRoot, "Snet.Deploy", "servers.json"));
    }

    /// <summary>校验旧配置后原样迁移，保留加密凭据、旧文件及已有的目标备份。</summary>
    /// <param name="destination">程序配置文件的绝对路径。</param>
    /// <param name="legacy">旧版本配置路径，无法定位用户目录时为空。</param>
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
    public static PortableWorkspace DeserializeWorkspace(string text)
    {
        bool legacy = text.TrimStart().StartsWith('[');
        var data = legacy ? new LocalWorkspace([], text.ToJsonEntity<List<LocalTarget>>()!)
            : text.ToJsonEntity<LocalWorkspace>() ?? throw new InvalidDataException();
        var servers = data.Servers.Select(Restore).ToList();
        if (legacy)
            PackageCatalog.Migrate(servers, data.Packages);
        return new(data.Packages, legacy ? servers : PackageCatalog.Materialize(servers, data.Packages));
    }

    /// <summary>读取可移植包，旧版单服务器格式仍然有效。</summary>
    public static PortableWorkspace ParseWorkspace(string text)
    {
        if (text.TrimStart().StartsWith('['))
        {
            var old = Parse(text);
            foreach (var target in old)
                target.PackageIds = [];
            var profiles = new List<PackageProfile>();
            PackageCatalog.Migrate(old, profiles);
            return new(profiles, old);
        }
        var data = text.ToJsonEntity<PortableWorkspace>() ?? throw new InvalidDataException();
        if (data.Packages.Count > 1000 || data.Servers.Count > 1000 || data.Packages.Count == 0)
            throw new InvalidDataException(Translate("清单为空或超出限制", "Empty or oversized manifest"));
        var map = data.Packages.ToDictionary(p => p.Id, p => PackageProfile.From(p.Settings, p.Name));
        foreach (var target in data.Servers)
            target.PackageIds = target.PackageIds.Select(id => map[id].Id).ToArray();
        var packages = map.Values.ToList();
        return new(packages, PackageCatalog.Materialize(data.Servers, packages));
    }

    /// <summary>导出包含独立包和绑定关系的可移植清单。</summary>
    public static string ExportWorkspace(PortableWorkspace data) => data.ToJson(options);

    /// <summary>将凭据绑定到服务器、用户名和认证方式，避免配置误配。</summary>
    static byte[] Identity(Target server) => JsonSerializer.SerializeToUtf8Bytes(new { server.Host, server.Port, server.User, server.Key });

    /// <summary>仅在本机记录中保存受当前 Windows 账户保护的口令。</summary>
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
    public static void Save(IEnumerable<Target> list, List<PackageProfile> packages)
    {
        SaveWorkspace(FileName, list, packages);
    }

    /// <summary>在目标目录内替换配置，并保留上一次成功保存的数据。</summary>
    internal static void SaveWorkspace(string destination, IEnumerable<Target> list, List<PackageProfile> packages)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        var tmp = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(tmp, new LocalWorkspace(packages, list.Select(Protect).ToList()).ToJson(options));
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
