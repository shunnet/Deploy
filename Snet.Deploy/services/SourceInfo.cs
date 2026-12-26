using System.IO.Compression;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace Snet.Deploy;

/// <summary>只读取本机项目或压缩包元数据，不执行项目中的构建逻辑。</summary>
public static class SourceInfo
{
    /// <summary>检查入口对应的运行时清单是否依赖 ASP.NET Core。</summary>
    public static bool RequiresWeb(string file, string entry)
    {
        using var zip = ZipFile.OpenRead(file);
        using var doc = Runtime(zip.GetEntry(Path.ChangeExtension(entry, ".runtimeconfig.json")));
        return doc.RootElement.GetProperty("runtimeOptions").GetRawText().Contains("Microsoft.AspNetCore.App", StringComparison.Ordinal);
    }

    /// <summary>限制运行时清单大小并关闭压缩包流。</summary>
    static JsonDocument Runtime(ZipArchiveEntry? entry)
    {
        if (entry == null || entry.Length > 1024 * 1024)
            throw new InvalidDataException(Translate("缺少有效的运行时清单", "Missing valid runtime manifest"));
        using var stream = entry.Open();
        return JsonDocument.Parse(stream);
    }

    /// <summary>识别唯一入口与框架，多入口或条件构建留给用户确认。</summary>
    public static (string Entry, int Net) Detect(string file)
    {
        if (!Path.IsPathFullyQualified(file) || file.StartsWith(@"\\") || !File.Exists(file))
            throw new FileNotFoundException(Translate("请选择本机项目或 ZIP", "Choose a local project or ZIP"));
        string entry;
        string? framework;
        if (file.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
        {
            using var zip = ZipFile.OpenRead(file);
            const string suffix = ".runtimeconfig.json";
            var manifests = zip.Entries.Where(item => !item.FullName.Contains('/') && item.Name.EndsWith(suffix, StringComparison.Ordinal)
                && zip.GetEntry(item.Name[..^suffix.Length] + ".dll") != null).Take(2).ToArray();
            if (manifests.Length != 1)
                throw new InvalidDataException(Translate("ZIP 根目录未找到唯一入口", "No unique entry in ZIP root"));
            entry = manifests[0].Name[..^suffix.Length] + ".dll";
            using var doc = Runtime(manifests[0]);
            framework = doc.RootElement.GetProperty("runtimeOptions").GetProperty("tfm").GetString();
        }
        else if (file.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase))
        {
            var properties = ProjectProperties(file);
            var names = properties.Where(x => x.Name.LocalName == "AssemblyName").Select(x => x.Value.Trim()).Distinct().ToArray();
            entry = (names.Length == 0 ? Path.GetFileNameWithoutExtension(file) : names.Length == 1 ? names[0] : "") + ".dll";
            var frameworks = properties.Where(x => x.Name.LocalName is "TargetFramework" or "TargetFrameworks")
                .SelectMany(x => x.Value.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)).Distinct().ToArray();
            framework = frameworks.Length == 1 ? frameworks[0] : null;
        }
        else
            throw new InvalidDataException(Translate("请选择 .csproj 或 .zip", "Choose .csproj or .zip"));
        var match = Regex.Match(framework ?? "", @"^net(\d+)\.0$");
        if (!Regex.IsMatch(entry, @"\A[A-Za-z0-9_][A-Za-z0-9_.-]*\.dll\z") || !match.Success || !int.TryParse(match.Groups[1].Value, out int net))
            throw new InvalidDataException(Translate("未能唯一识别入口或 .NET 版本", "Cannot determine a unique entry or .NET version"));
        return (entry, net);
    }

    /// <summary>使用有大小限制的只读 XML 解析器提取直接声明的属性。</summary>
    static List<XElement> ProjectProperties(string file)
    {
        using var stream = File.OpenRead(file);
        using var reader = XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, MaxCharactersInDocument = 2097152 });
        return XDocument.Load(reader).Root!.Elements("PropertyGroup").Elements().ToList();
    }

    /// <summary>仅为列表显示读取版本提示，不影响部署时按构建产物判定版本。</summary>
    public static string VersionHint(Target source)
    {
        if (!Path.IsPathFullyQualified(source.Source) || source.Source.StartsWith(@"\\") || !File.Exists(source.Source))
            return "";
        if (source.IsZip)
            return Remote.PackageVersion(source.Source, source.Entry);
        if (!source.Source.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase))
            return "";
        var versions = ProjectProperties(source.Source).Where(x => x.Name.LocalName == "Version")
            .Select(x => x.Value.Trim()).Distinct().ToList();
        return versions.Count == 1 && Target.ValidVersion(versions[0]) ? versions[0] : "";
    }
}
