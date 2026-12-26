namespace Snet.Deploy;

/// <summary>在可复制的 systemd 单元和部署工具支持的启动参数之间转换。</summary>
public static class ServiceUnit
{
    /// <summary>合并为可编辑的 NAME=value 文本，生成服务时添加 systemd 引号。</summary>
    public static string EnvironmentText(Target target, bool unitFormat = false)
    {
        var lines = target.EnvironmentLines.Split('\n', StringSplitOptions.RemoveEmptyEntries).ToList();
        if (target.ListenUrl != "")
            lines.Add("ASPNETCORE_URLS=" + target.ListenUrl);
        return string.Join(Environment.NewLine, !unitFormat ? lines : lines.Select(line => $"Environment=\"{line}\""));
    }

    /// <summary>兼容 NAME=value 与 systemd 引号格式，单独提取监听地址供部署检查。</summary>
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
            if (line.StartsWith("Environment=", StringComparison.Ordinal))
                line = line["Environment=".Length..].Trim();
            AddVariable(variables, line, number);
        }
        variables.Remove("ASPNETCORE_URLS", out var listen);
        return source with
        {
            EnvironmentLines = string.Join("\n", variables.Select(x => x.Key + "=" + x.Value)),
            ListenUrl = listen ?? ""
        };
    }

    /// <summary>解析单行并拒绝重名项，保留值内的等号和大小写。</summary>
    static void AddVariable(Dictionary<string, string> variables, string value, int number)
    {
        if (value.Length >= 2 && value[0] is '"' or '\'' && value[^1] == value[0])
            value = value[1..^1];
        var env = value.Split('=', 2);
        if (env.Length != 2 || env[0].Length == 0 || !variables.TryAdd(env[0], env[1]))
            throw Invalid(number);
    }

    /// <summary>生成完整配置，运行用户和版本链接由服务器设置管理。</summary>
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
                AddVariable(variables, value, number);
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
            DotnetPath = "",
            Entry = parts[1].Split('/')[^1],
            Arguments = parts.Length > 2 ? parts[2] : "",
            EnvironmentLines = string.Join("\n", variables.Select(x => x.Key + "=" + x.Value)),
            ListenUrl = listen ?? "",
            RestartOnFailure = items.GetValueOrDefault("[Service]Restart") != "no",
            AlwaysRestart = items.GetValueOrDefault("[Service]Restart") == "always",
            RestartSeconds = delay
        };
        result.ValidateStartup();
        return result;
    }

    /// <summary>提示出错位置，不回显用户粘贴的环境变量值。</summary>
    static InvalidDataException Invalid(int line) => new(Translate($"第 {line} 行指令不支持、重复或格式错误", $"Line {line}: unsupported, duplicate or invalid directive"));
}
