using System.Globalization;
using System.Text;

namespace Snet.Deploy;

/// <summary>快捷命令和批量运维的共享变量白名单。只进行一次替换，每个值单独作为 shell 字面量传入。</summary>
internal static class QuickTemplate
{
    /// <summary>需要实际部署包关联的变量。</summary>
    internal static IReadOnlyList<string> PackageVariables { get; } =
        ["PackageName", "ServiceName", "ServiceUnit", "DeployPath", "CurrentPath", "Entry", "ListenIP", "ListenPort", "Version"];

    /// <summary>编辑器插入选项。不能枚举或反射其他服务器属性。</summary>
    internal static IReadOnlyList<string> Variables { get; } =
        ["ServerName", "ServerIP", "SSHPort", "User", "Project", "DotnetPath", .. PackageVariables];

    /// <summary>检查命令行及模板位置，不要求编辑时有在线的服务器。</summary>
    /// <param name="command">尚未替换的单行命令。</param>
    internal static void Validate(string command)
    {
        if (!ValidText(command, 4096))
            throw new InvalidDataException(Translate("请填写一行命令，最长 4096 个字符。", "Enter one command line of up to 4096 characters."));
        if (command.Contains("{{", StringComparison.Ordinal) || command.Contains("}}", StringComparison.Ordinal))
            Substitute(command, _ => "x");
    }

    /// <summary>排除终端控制字符及影响人工审阅的方向控制符。</summary>
    /// <param name="value">待保存、显示或发送的值。</param>
    /// <param name="limit">长度上限。</param>
    /// <returns>非空且可按原样显示的单行文本。</returns>
    internal static bool ValidText(string? value, int limit) =>
        !string.IsNullOrWhiteSpace(value) && value.Length <= limit &&
        !value.Any(c => char.IsControl(c) || char.GetUnicodeCategory(c) is UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator);

    /// <summary>使用有效的单机配置生成命令。批量运行方自行选择授权通道。</summary>
    /// <param name="command">已审核的命令模板。</param>
    /// <param name="target">当前服务器或绑定专属配置后的执行目标。</param>
    /// <param name="packageName">关联部署包名称。</param>
    /// <param name="version">现场读取的当前版本，不能使用本地待发布版本替代。</param>
    /// <returns>不含 sudo 凭据和包装的单行文本。</returns>
    internal static string Expand(QuickCommand command, Target target, string packageName = "", string version = "")
    {
        Validate(command.Command);
        if (command.RequiresPackage && (target.ActivePackageId == Guid.Empty || !target.PackageIds.Contains(target.ActivePackageId)))
            throw new InvalidDataException(Translate("请先选择已关联的部署包。", "Select a linked package first."));
        string text = command.Command;
        if (command.IsBuiltIn && target.UserService && text.Contains("{{ServiceUnit}}", StringComparison.Ordinal))
            text = text.Insert(text.IndexOf(' '), " --user");
        var listener = Target.ParseListener(target.ListenUrl.Split(';', 2)[0]);
        string Value(string key) => key switch
        {
            "ServerName" => target.Name,
            "ServerIP" => target.Host,
            "SSHPort" => target.Port.ToString(CultureInfo.InvariantCulture),
            "User" => target.User,
            "Project" => target.Project,
            "PackageName" => packageName,
            "ServiceName" => target.Service,
            "ServiceUnit" => target.Service.Length > 0 ? target.Unit : "",
            "DeployPath" => target.Folder,
            "CurrentPath" => target.Folder.Length > 0 ? target.Folder.TrimEnd('/') + "/current" : "",
            "Entry" => target.Entry,
            "ListenIP" => listener?.Host ?? "",
            "ListenPort" => listener?.Port.ToString(CultureInfo.InvariantCulture) ?? "",
            "Version" => Target.ValidVersion(version) ? version : "",
            "DotnetPath" => target.DotnetPath,
            _ => ""
        };
        if (text.Contains("{{", StringComparison.Ordinal)) text = Substitute(text, Value);
        if (!ValidText(text, 4096))
            throw new InvalidDataException(Translate("展开后的命令超过 4096 字符。", "Expanded command exceeds 4096 characters."));
        return text;
    }

    /// <summary>交互终端仅在管理员命令中使用标准 sudo 提示，用户级服务保持原用户。</summary>
    /// <param name="command">命令的权限设置。</param>
    /// <param name="target">当前执行主机与包。</param>
    /// <param name="packageName">当前包名称。</param>
    /// <param name="version">当前已部署版本。</param>
    /// <returns>供人工核对的单行终端命令。</returns>
    internal static string TerminalLine(QuickCommand command, Target target, string packageName, string version)
    {
        string line = Expand(command, target, packageName, version);
        if (command.RequiresAdmin && !(command.ServiceAction.Length > 0 && target.UserService))
            line = "sudo -- bash -c " + Quote(line);
        if (line.Length > 4096)
            throw new InvalidDataException(Translate("管理员命令过长。", "Administrator command is too long."));
        return line;
    }

    /// <summary>按 POSIX shell 规则表示单个不可解释的字符串。</summary>
    /// <param name="value">已通过单行检查的值。</param>
    /// <returns>可直接作为参数拼接的带引号值。</returns>
    private static string Quote(string value) => "'" + value.Replace("'", "'\\''") + "'";

    /// <summary>变量必须位于普通参数中，拒绝在引号、转义、嵌套表达式内插值。</summary>
    /// <param name="input">单行模板。</param>
    /// <param name="value">按白名单取值，不递归展开。</param>
    /// <returns>已安全替换参数的文本。</returns>
    private static string Substitute(string input, Func<string, string> value)
    {
        var output = new StringBuilder(input.Length);
        char quote = '\0';
        InvalidDataException BadSyntax() => new(Translate("请将 {{变量}} 放在引号外，避免转义和嵌套表达式。", "Place {{variables}} outside quotes. Avoid escapes and nested expressions."));
        for (int i = 0; i < input.Length; i++)
        {
            char ch = input[i];
            char next = i + 1 < input.Length ? input[i + 1] : '\0';
            if (ch == '{' && next == '{')
            {
                if (quote != '\0') throw BadSyntax();
                int end = input.IndexOf("}}", i + 2, StringComparison.Ordinal);
                if (end < 0) throw BadSyntax();
                string key = input[(i + 2)..end];
                if (!Variables.Contains(key))
                    throw new InvalidDataException(Translate("未知变量。请使用变量列表。", "Unknown variable. Choose a listed variable."));
                string item = value(key);
                if (!ValidText(item, 1024))
                    throw new InvalidDataException(Translate("当前目标缺少有效值 ", "No valid value for ") + "{{" + key + "}}");
                output.Append(Quote(item));
                i = end + 1;
                continue;
            }
            if (ch == '}' && next == '}' || quote != '\'' &&
                (ch is '\\' or '\u0060' || ch == '$' && next is '(' or '{' or '\'' or '"' || ch == '<' && next == '<'))
                throw BadSyntax();
            if (ch == quote) quote = '\0';
            else if (quote == '\0' && ch is '\'' or '"') quote = ch;
            output.Append(ch);
        }
        if (quote != '\0') throw BadSyntax();
        return output.ToString();
    }
}
