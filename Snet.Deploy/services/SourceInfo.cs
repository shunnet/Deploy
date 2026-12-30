using System.IO.Compression;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace Snet.Deploy;

/// <summary>只读取本机项目或压缩包元数据，不执行项目中的构建逻辑。</summary>
public static class SourceInfo
{
    /// <summary>为文件内容、访问权限等底层错误补充当前语言的来源类型，保留原始诊断。</summary>
    /// <param name="settings">待检查的包设置。</param>
    /// <param name="error">读取或解析异常。</param>
    /// <returns>用于警告、导入报告和部署日志的说明。</returns>
    internal static string FailureDetail(Target settings, Exception error)
    {
        if (error is FileNotFoundException or DirectoryNotFoundException)
            return Translate("项目或 ZIP 不存在，请重新选择本机路径", "Project or ZIP missing. Select a local file.");
        var label = settings.IsZip ? Translate("ZIP 检查失败", "ZIP check failed")
            : Translate("项目文件检查失败", "Project file check failed");
        return label + " · " + error.Message;
    }

    /// <summary>先归一化再判定绝对路径，阻止以混合分隔符书写的 UNC 路径。</summary>
    /// <param name="path">待读取的项目、ZIP 或密钥路径。</param>
    /// <returns>使用本机绝对路径语法时返回真。</returns>
    internal static bool IsLocalPath(string path) => Path.IsPathFullyQualified(path) &&
        (!OperatingSystem.IsWindows() || !Path.GetFullPath(path).StartsWith(@"\\", StringComparison.Ordinal));

    /// <summary>验证来源并从 ZIP 清单或项目直接声明识别 Web 框架，发布后仍需按产物复核。</summary>
    /// <param name="target">要在本机检查的目标。</param>
    /// <param name="token">取消当前来源检查，包含 ZIP 目录遍历。</param>
    /// <returns>有明确 ASP.NET Core 依赖时返回真。</returns>
    internal static bool CheckPrerequisites(Target target, CancellationToken token = default)
    {
        bool web = target.CheckSource(token);
        if (target.IsZip)
            return web;
        using var stream = File.OpenRead(target.Source);
        using var reader = XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, MaxCharactersInDocument = 2097152 });
        var root = XDocument.Load(reader).Root!;
        if (root.Name.LocalName != "Project")
            throw new InvalidDataException(Translate("项目文件缺少 Project 根节点", "Missing Project root in project file"));
        return ((string?)root.Attribute("Sdk"))?.Split('/')[0].Equals("Microsoft.NET.Sdk.Web", StringComparison.OrdinalIgnoreCase) == true ||
            root.Descendants("FrameworkReference").Any(item => (string?)item.Attribute("Include") == "Microsoft.AspNetCore.App" &&
                item.Attribute("Condition") == null && item.Parent?.Attribute("Condition") == null);
    }

    /// <summary>检查入口对应的运行时清单是否依赖 ASP.NET Core。</summary>
    /// <param name="file">本机 ZIP 路径。</param>
    /// <param name="entry">入口 DLL 文件名。</param>
    /// <returns>运行清单要求 Web 运行时时返回真。</returns>
    public static bool RequiresWeb(string file, string entry)
    {
        using var zip = ZipFile.OpenRead(file);
        using var doc = Runtime(zip.GetEntry(Path.ChangeExtension(entry, ".runtimeconfig.json")));
        return doc.RootElement.GetProperty("runtimeOptions").GetRawText().Contains("Microsoft.AspNetCore.App", StringComparison.Ordinal);
    }

    /// <summary>限制运行时清单大小并关闭压缩包流。</summary>
    /// <param name="entry">压缩包中的运行配置条目。</param>
    /// <returns>调用方负责释放的 JSON 文档。</returns>
    static JsonDocument Runtime(ZipArchiveEntry? entry)
    {
        if (entry == null || entry.Length > 1024 * 1024)
            throw new InvalidDataException(Translate("缺少有效的运行时清单", "Missing valid runtime manifest"));
        using var stream = entry.Open();
        return JsonDocument.Parse(stream);
    }

    /// <summary>识别唯一入口与框架，多入口或条件构建留给用户确认。</summary>
    /// <param name="file">本机项目文件或发布 ZIP。</param>
    /// <returns>唯一入口程序集与 .NET 主版本。</returns>
    public static (string Entry, int Net) Detect(string file)
    {
        if (!IsLocalPath(file) || !File.Exists(file))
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
    /// <param name="file">本机项目文件路径。</param>
    /// <returns>直接声明的项目属性集合。</returns>
    static List<XElement> ProjectProperties(string file)
    {
        using var stream = File.OpenRead(file);
        using var reader = XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, MaxCharactersInDocument = 2097152 });
        return XDocument.Load(reader).Root!.Elements("PropertyGroup").Elements().ToList();
    }

    /// <summary>仅为列表显示读取版本提示，不影响部署时按构建产物判定版本。</summary>
    /// <param name="source">待展示的包配置。</param>
    /// <returns>可确定的版本号，未知时为空。</returns>
    public static string VersionHint(Target source)
    {
        if (!IsLocalPath(source.Source) || !File.Exists(source.Source))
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
