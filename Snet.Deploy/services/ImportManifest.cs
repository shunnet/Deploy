using System.Collections.Immutable;
using System.Text.Json;

namespace Snet.Deploy;

/// <summary>隔离交换清单中格式异常的记录，拒绝歧义标识，重建本机独立的包关联。</summary>
internal static class ImportManifest
{
    static readonly JsonSerializerOptions options = new() { RespectNullableAnnotations = true, AllowDuplicateProperties = false };

    /// <summary>根结构无效时停止导入，单条记录错误交给审核界面。</summary>
    /// <param name="text">交换文件的 JSON 文本。</param>
    /// <returns>独立的候选工作区及无法解析的记录。</returns>
    public static PortableWorkspace Parse(string text)
    {
        using var document = JsonDocument.Parse(text);
        var root = document.RootElement;
        var result = new PortableWorkspace([], []);
        if (root.ValueKind == JsonValueKind.Array)
        {
            ValidateArray(root, 1);
            foreach (var server in ReadRows<Target>(root, result, App.Translate("Server")))
            {
                try { ServerGroups.Validate(server); }
                catch (InvalidDataException error)
                {
                    result.Issues.Add((server.Name, error.Message));
                    continue;
                }
                if (!server.PackageOverrides.IsEmpty)
                    result.Issues.Add((server.Name, App.Translate("专属配置必须随部署包清单导入")));
                else
                    result.Servers.Add(server with { PackageIds = [] });
            }
            PackageCatalog.Migrate(result.Servers, result.Packages);
            return result;
        }

        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty(nameof(result.Packages), out var packages)
            || !root.TryGetProperty(nameof(result.Servers), out var servers))
            throw new InvalidDataException(App.Translate("清单缺少部署包或服务器列表"));
        ValidateArray(packages, 1);
        ValidateArray(servers, 0);
        if (root.TryGetProperty(nameof(result.Groups), out var directory))
        {
            if (directory.ValueKind != JsonValueKind.Array || directory.GetArrayLength() > 2000)
                throw new InvalidDataException(App.Translate("无效分组清单"));
            var groups = new List<ServerGroupPath>();
            foreach (var entry in ReadRows<ServerGroupPath>(directory, result, App.Translate("分组")))
            {
                try { groups.AddRange(ServerGroups.ValidateDirectory([entry])); }
                catch (InvalidDataException error) { result.Issues.Add((App.Translate("分组"), error.Message)); }
            }
            result = result with { Groups = groups.Distinct().ToArray() };
        }
        var lookup = new Dictionary<Guid, PackageProfile>();
        foreach (var group in ReadRows<PackageProfile>(packages, result, App.Translate("Package")).GroupBy(p => p.Id))
        {
            var package = group.First();
            if (group.Key == Guid.Empty || group.Count() != 1 || package.Settings == null ||
                !package.Settings.PackageOverrides.IsEmpty || string.IsNullOrWhiteSpace(package.Name))
            {
                result.Issues.Add((package.Name ?? App.Translate("Package"),
                    App.Translate("InvalidPackageNameOrSettingsOr")));
                continue;
            }
            var profile = PackageProfile.From(package.Settings, package.Name);
            lookup.Add(group.Key, profile);
            result.Packages.Add(profile);
        }

        foreach (var server in ReadRows<Target>(servers, result, App.Translate("Server")))
        {
            try
            {
                ServerGroups.Validate(server);
                if (server.PackageIds is not { Length: > 0 and <= 1000 })
                    throw new InvalidDataException(App.Translate("缺少有效的部署包关联"));
                // 按原标识校验关联，再将专属配置与部署顺序一同迁移，不能依据包名或下标匹配。
                var profiles = PackageCatalog.ResolveIndexed(server, lookup);
                var remapped = server with
                {
                    PackageIds = profiles.Select(profile => profile.Id).ToArray(),
                    PackageOverrides = server.PackageOverrides.ToImmutableDictionary(pair => lookup[pair.Key].Id, pair => pair.Value)
                };
                result.Servers.Add(profiles[0].Bind(remapped));
            }
            catch (InvalidDataException error) { result.Issues.Add((server.Name, error.Message)); }
        }
        return result;
    }

    /// <summary>限制导入记录数量，同时允许只导入部署包。</summary>
    /// <param name="rows">候选记录数组。</param>
    /// <param name="minimum">该数组的最小合法长度。</param>
    static void ValidateArray(JsonElement rows, int minimum)
    {
        if (rows.ValueKind != JsonValueKind.Array || rows.GetArrayLength() < minimum || rows.GetArrayLength() > 1000)
            throw new InvalidDataException(App.Translate("清单为空或超出限制"));
    }

    /// <summary>按原顺序反序列化，字段类型错误不会导致整个清单丢失。</summary>
    /// <typeparam name="T">服务器或独立部署包。</typeparam>
    /// <param name="rows">已限定条数的记录数组。</param>
    /// <param name="workspace">用于记录格式错误的候选工作区。</param>
    /// <param name="label">审核界面的记录类型。</param>
    /// <returns>结构上可以继续自检的记录。</returns>
    static IEnumerable<T> ReadRows<T>(JsonElement rows, PortableWorkspace workspace, string label) where T : class
    {
        int index = 0;
        foreach (var item in rows.EnumerateArray())
        {
            index++;
            T value;
            try { value = item.Deserialize<T>(options) ?? throw new JsonException(); }
            catch (Exception error) when (error is JsonException or ArgumentException or FormatException)
            {
                workspace.Issues.Add(($"{label} #{index}", App.Translate("InvalidRowCheckFieldTypesNull")));
                continue;
            }
            yield return value;
        }
    }
}
