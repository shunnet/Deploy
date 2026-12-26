namespace Snet.Deploy;

/// <summary>在可复制的 systemd 单元和部署工具支持的启动参数之间转换。</summary>
public static class ServiceUnit
{
    /// <summary>合并为可编辑的 NAME=value 文本，生成服务时添加 systemd 引号。</summary>
    /// <param name="target">含普通环境变量和监听地址的发布配置。</param>
    /// <param name="unitFormat">是否以带引号的 systemd 指令形式输出。</param>
    /// <returns>按行分隔的非敏感环境变量。</returns>
    public static string EnvironmentText(Target target, bool unitFormat = false)
    {
        var lines = target.EnvironmentLines.Split('\n', StringSplitOptions.RemoveEmptyEntries).ToList();
        if (target.ListenUrl != "")
            lines.Add("ASPNETCORE_URLS=" + target.ListenUrl);
        return string.Join(Environment.NewLine, !unitFormat ? lines : lines.Select(line => $"Environment=\"{line}\""));
    }

    /// <summary>兼容 NAME=value 与 systemd 引号格式，单独提取监听地址供部署检查。</summary>
    /// <param name="source">保留其他设置的发布配置。</param>
    /// <param name="text">环境变量编辑内容。</param>
    /// <returns>填入环境变量与监听地址的配置副本。</returns>
    public static Target ApplyEnvironment(Target source, string text)
    {
        var variables = new Dictionary<string, string>();
        int number = 0;
        foreach (var raw in text.ReplaceLineEndings("\n").Split('\n'))
        {
            number++;
            var line = raw.Trim();
            if (line == "" || line[0] is '#' or ';')
                continue;
            AddVariable(variables, Assignment(line), number);
        }
        variables.Remove("ASPNETCORE_URLS", out var listen);
        return source with
        {
            EnvironmentLines = string.Join("\n", variables.Select(x => x.Key + "=" + x.Value)),
            ListenUrl = listen ?? ""
        };
    }

    /// <summary>移除可选 systemd 前缀，供环境编辑器与单元解析共用。</summary>
    /// <param name="line">一行去除首尾空格的变量或指令。</param>
    /// <returns>不含外层引号的变量赋值。</returns>
    static string Assignment(string line)
    {
        int separator = line.IndexOf('=');
        if (separator >= 0 && line[..separator].TrimEnd() == "Environment")
            line = line[(separator + 1)..].Trim();
        return line.Length >= 2 && line[0] is '"' or '\'' && line[^1] == line[0] ? line[1..^1] : line;
    }

    /// <summary>仅编辑首个监听端点，保留本行引号、其他端点及注释。完整清空时提升下一个端点。</summary>
    /// <param name="text">环境变量编辑内容。</param>
    /// <param name="host">编辑中的主机名或 IP。</param>
    /// <param name="port">编辑中的端口。</param>
    /// <returns>保留原有环境变量格式的新文本。</returns>
    internal static string UpdateEndpoint(string text, string host, string port)
    {
        const string prefix = "ASPNETCORE_URLS=";
        var lines = text.ReplaceLineEndings("\n").Split('\n').ToList();
        bool clear = host.Length == 0 && port.Length == 0;
        int index = lines.FindIndex(line => Assignment(line.Trim()).StartsWith(prefix, StringComparison.Ordinal));
        if (index < 0)
        {
            if (clear)
                return text;
            var separator = text.Length == 0 || text.EndsWith('\n') ? "" : Environment.NewLine;
            return text + separator + prefix + $"http://{host}:{port}";
        }
        string raw = lines[index];
        string urls = Assignment(raw.Trim())[prefix.Length..];
        int start = raw.IndexOf(prefix, StringComparison.Ordinal) + prefix.Length;
        int separatorIndex = urls.IndexOf(';');
        string rest = separatorIndex < 0 ? "" : urls[separatorIndex..];
        if (clear && rest.Length == 0)
            lines.RemoveAt(index);
        else
        {
            string scheme = urls.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ? "https" : "http";
            string value = clear ? rest[1..] : $"{scheme}://{host}:{port}{rest}";
            lines[index] = raw[..start] + value + raw[(start + urls.Length)..];
        }
        return string.Join(Environment.NewLine, lines);
    }

    /// <summary>解析单行并拒绝重名项，保留值内的等号和大小写。</summary>
    /// <param name="variables">当前已解析的唯一变量名集合。</param>
    /// <param name="value">去除指令前缀和外层引号的变量赋值。</param>
    /// <param name="number">用于错误提示的原始行号。</param>
    static void AddVariable(Dictionary<string, string> variables, string value, int number)
    {
        var env = value.Split('=', 2);
        if (env.Length != 2 || env[0].Length == 0 || !variables.TryAdd(env[0], env[1]))
            throw Invalid(number);
    }

    /// <summary>生成完整配置，运行用户和版本链接由服务器设置管理。</summary>
    /// <param name="target">服务启动设置。</param>
    /// <returns>完整 systemd 单元文本。</returns>
    public static string Format(Target target)
    {
        var lines = new List<string>
        {
            "[Unit]", "Description=" + (target.UnitDescription == "" ? target.Service : target.UnitDescription),
            "After=network-online.target", "Wants=network-online.target", "", "[Service]", "Type=simple"
        };
        if (!target.UserService)
            lines.Add("User=" + target.User);
        lines.Add("WorkingDirectory=" + target.Folder.TrimEnd('/') + "/current");
        var environment = EnvironmentText(target, true);
        if (environment != "")
            lines.Add(environment);
        lines.Add("ExecStart=" + target.StartCommand);
        lines.Add("Restart=" + target.RestartPolicy);
        lines.Add("RestartSec=" + target.RestartSeconds);
        lines.Add("");
        lines.Add("[Install]");
        lines.Add("WantedBy=" + (target.UserService ? "default.target" : "multi-user.target"));
        return string.Join(Environment.NewLine, lines);
    }

    /// <summary>严格解析支持的指令，仅返回结构化参数，不向远端发送粘贴的原始脚本。</summary>
    /// <param name="text">完整的 systemd 单元文本。</param>
    /// <param name="source">接收解析结果的草稿，用户和工作目录按服务器适配。</param>
    /// <returns>已检查启动参数的新配置，服务范围由 WantedBy 决定。</returns>
    public static Target Parse(string text, Target source)
    {
        if (text.Length > 16384)
            throw new InvalidDataException(Translate("服务配置超过 16384 个字符", "Unit exceeds 16384 characters"));
        var items = new Dictionary<string, string>();
        var variables = new Dictionary<string, string>();
        string section = "";
        int number = 0;
        foreach (var raw in text.ReplaceLineEndings("\n").Split('\n'))
        {
            number++;
            var line = raw.Trim();
            if (line.Length == 0 || line[0] is '#' or ';')
                continue;
            if (line is "[Unit]" or "[Service]" or "[Install]")
            {
                section = line;
                continue;
            }
            var pair = line.Split('=', 2, StringSplitOptions.TrimEntries);
            if (pair.Length != 2 || pair[1] == "")
                throw Invalid(number);
            var key = section + pair[0];
            string value = pair[1];
            if (key == "[Service]Environment")
            {
                AddVariable(variables, Assignment(line), number);
                continue;
            }
            bool supported = key switch
            {
                "[Unit]Description" or "[Service]User" or "[Service]WorkingDirectory" or "[Service]ExecStart" or "[Service]RestartSec" => true,
                "[Unit]After" or "[Unit]Wants" => value == "network-online.target",
                "[Service]Type" => value == "simple",
                "[Service]Restart" => value is "always" or "on-failure" or "no",
                "[Install]WantedBy" => value is "default.target" or "multi-user.target",
                _ => false
            };
            if (!supported || !items.TryAdd(key, value))
                throw Invalid(number);
        }
        if (!items.ContainsKey("[Unit]Description") || !items.ContainsKey("[Install]WantedBy") ||
            !items.TryGetValue("[Service]ExecStart", out var command))
            throw new InvalidDataException(Translate("需要完整的 Description、ExecStart 和 WantedBy", "Description, ExecStart and WantedBy are required"));
        var parts = command.Split(' ', 3, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2 || parts[0] != "dotnet" && !parts[0].EndsWith("/dotnet", StringComparison.Ordinal) || !parts[1].EndsWith(".dll", StringComparison.Ordinal) ||
            !int.TryParse(items.GetValueOrDefault("[Service]RestartSec", "5"), out int delay))
            throw new InvalidDataException(Translate("请检查 ExecStart 的 dotnet、DLL 和 RestartSec 秒数", "Check ExecStart runtime, DLL and RestartSec seconds"));
        variables.Remove("ASPNETCORE_URLS", out var listen);
        var result = source with
        {
            UnitDescription = items["[Unit]Description"] == source.Service ? "" : items["[Unit]Description"],
            UserService = items["[Install]WantedBy"] == "default.target",
            DotnetPath = "",
            Entry = parts[1].Split('/')[^1],
            Arguments = parts.Length > 2 ? parts[2] : "",
            EnvironmentLines = string.Join("\n", variables.Select(x => x.Key + "=" + x.Value)),
            ListenUrl = listen ?? "",
            RestartOnFailure = items.GetValueOrDefault("[Service]Restart", "no") != "no",
            AlwaysRestart = items.GetValueOrDefault("[Service]Restart") == "always",
            RestartSeconds = delay
        };
        result.ValidateStartup();
        return result;
    }

    /// <summary>提示出错位置，不回显用户粘贴的环境变量值。</summary>
    /// <param name="line">原始指令所在行。</param>
    /// <returns>适合显示给用户的格式错误。</returns>
    static InvalidDataException Invalid(int line) => new(Translate($"第 {line} 行指令不支持、重复或格式错误", $"Line {line}: unsupported, duplicate or invalid directive"));
}
