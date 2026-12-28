using System.Globalization;
using System.Text;

namespace Snet.Deploy;

/// <summary>为 Ubuntu 上的普通安装文件生成待核对的命令，不连接服务器或执行命令。</summary>
/// <param name="File">用户点击的安装文件。</param>
/// <param name="Command">默认在命令台中展示的单行命令。</param>
/// <param name="AdminCommand">仅自解压安装器和安装脚本可由用户选择提权。</param>
internal sealed record RemoteInstaller(RemoteEntry File, string Command, string? AdminCommand)
{
    /// <summary>当前安装器是否允许手动切换 sudo。</summary>
    public bool CanElevate => AdminCommand != null;

    /// <summary>仅当用户选择管理员安装或主动准备重试时开启，不持久化。</summary>
    internal bool UseAdmin { get; init; }

    /// <summary>无需切换权限时，标明使用的安装工具或用户目录。</summary>
    public string Method => Format(File.Name) switch
    {
        ".deb" => "sudo apt",
        ".snap" => "sudo snap",
        ".flatpak" or ".flatpakref" => "Flatpak",
        ".appimage" => "~/.local/bin",
        _ => ""
    };

    /// <summary>只根据已读取的目录项判断菜单可见性，不逐个访问远程文件。</summary>
    /// <param name="entry">当前右键选中的条目。</param>
    /// <returns>有对应 Ubuntu 安装方式的普通文件返回真。</returns>
    internal static bool Supports(RemoteEntry entry) => entry is
        { IsDirectory: false, IsLink: false, IsRegularFile: true, Size: > 0 } && Format(entry.Name) != null;

    /// <summary>区分可选 sudo 的安装器与自带固定权限策略的包管理器。</summary>
    /// <param name="entry">当前目录项。</param>
    /// <returns>允许显式选择管理员身份的安装文件返回真。</returns>
    internal static bool SupportsElevation(RemoteEntry entry) => Supports(entry) &&
        Format(entry.Name) is ".run" or ".bundle" or ".bin" or ".sh" or ".bash";

    /// <summary>匹配完整后缀。脚本和二进制数据要求名称具备安装特征，避免误报普通运维脚本和模型。</summary>
    /// <param name="name">不含目录的远程文件名。</param>
    /// <returns>规范化的安装文件后缀，无法识别时返回空。</returns>
    private static string? Format(string name)
    {
        int dot = name.LastIndexOf('.');
        if (dot <= 0 || name[0] == '.') return null;
        string extension = name[dot..].ToLowerInvariant();
        if (extension is ".sh" or ".bash" or ".bin")
        {
            string stem = name[..dot].ToLowerInvariant();
            if (stem.Contains("uninstall") || stem.Contains("remove") ||
                !stem.Split(['-', '_', '.', ' ']).Any(word => word is "install" or "installer" or "setup" or "linux"))
                return null;
            return extension;
        }
        return extension is ".deb" or ".run" or ".bundle" or ".snap" or ".flatpak" or ".flatpakref" or ".appimage"
            ? extension : null;
    }

    /// <summary>复核父目录和文件名，以当前目录运行安装器，执行前再核对文件类型、大小和修改时间。</summary>
    /// <param name="folder">当前目录列表对应的绝对路径。</param>
    /// <param name="entry">选中的安装文件快照。</param>
    /// <param name="asAdmin">用户是否从管理员安装入口打开。</param>
    /// <returns>当前命令台可使用的一次性命令草稿。</returns>
    internal static RemoteInstaller Prepare(string folder, RemoteEntry entry, bool asAdmin = false)
    {
        if (!Supports(entry) || RemotePath.Child(folder, entry.Name) != entry.Path || !RemotePath.CanModify(entry.Path) ||
            entry.Path.Any(c => CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.Format || c is '\u2028' or '\u2029'))
            throw new InvalidDataException(Translate("安装文件或目录无效，请刷新后重试。", "Invalid installer or folder. Refresh and retry."));

        var stamp = new DateTimeOffset(entry.Modified).ToUnixTimeSeconds();
        string prefix = $"cd -- {Quote(folder)} && (pkg={Quote("./" + entry.Name)}; " +
            "if [ ! -f \"$pkg\" ] || [ -L \"$pkg\" ] || [ \"$(stat -c %s:%Y -- \"$pkg\")\" != " +
            FormattableString.Invariant($"'{entry.Size}:{stamp}' ]; then echo ") +
            Quote(Translate("文件已改变，请刷新目录。", "File changed. Refresh the folder.")) + " >&2; exit 1; fi; ";
        var format = Format(entry.Name);
        string action = format switch
        {
            ".deb" => "sudo apt install \"$pkg\"",
            ".snap" => "sudo snap install \"$pkg\"",
            ".flatpak" => "flatpak install --user --bundle \"$pkg\"",
            ".flatpakref" => "flatpak install --user --from \"$pkg\"",
            ".appimage" => "dest=\"$HOME/.local/bin/${pkg#./}\"; if [ -e \"$dest\" ] || [ -L \"$dest\" ]; then " +
                "echo " + Quote(Translate("目标文件已存在", "Destination already exists")) +
                " >&2; exit 1; fi; install -Dm755 -- \"$pkg\" \"$dest\" && echo \"$dest\"",
            ".sh" or ".bash" => "bash -- \"$pkg\"",
            ".run" or ".bin" or ".bundle" => "chmod u+x -- \"$pkg\" && \"$pkg\"",
            _ => throw new InvalidDataException(Translate("不支持该安装包。", "Unsupported installer."))
        };
        string? admin = format switch
        {
            ".sh" or ".bash" => "sudo bash -- \"$pkg\"",
            ".run" or ".bin" or ".bundle" => "chmod u+x -- \"$pkg\" && sudo -- \"$pkg\"",
            _ => null
        };
        string command = prefix + action + ")";
        string? elevated = admin == null ? null : prefix + admin + ")";
        if (Encoding.UTF8.GetByteCount(elevated ?? command) > 4095)
            throw new InvalidDataException(Translate("路径太长，请将安装包放到较短的路径。", "Move the installer to a shorter path."));
        return new RemoteInstaller(entry, command, elevated) { UseAdmin = asAdmin && elevated != null };
    }

    /// <summary>只匹配本次安装新增的完整权限错误行，不因普通提示或命令回显而建议提权。</summary>
    /// <param name="output">终端已去除控制序列的输出快照。</param>
    /// <param name="completedLines">本次读取中新完成的行数。</param>
    /// <returns>安装器明确要求管理员权限时返回真。</returns>
    internal static bool RequiresAdmin(ReadOnlySpan<char> output, int completedLines)
    {
        int end = output.LastIndexOf('\n');
        while (end >= 0 && completedLines-- > 0)
        {
            int before = output[..end].LastIndexOf('\n');
            var line = output[(before + 1)..end].Trim().TrimEnd('.');
            if (line.StartsWith("ERROR:", StringComparison.OrdinalIgnoreCase))
                line = line[6..].TrimStart();
            if (line.Equals("You need to run the installer as superuser (root account)", StringComparison.OrdinalIgnoreCase) ||
                line.Equals("This installer must be run as root", StringComparison.OrdinalIgnoreCase) ||
                line.Equals("This script must be run as root", StringComparison.OrdinalIgnoreCase))
                return true;
            end = before;
        }
        return false;
    }

    /// <summary>把路径作为单个 POSIX Shell 字符串处理，保留空格、单引号和特殊符号。</summary>
    /// <param name="value">已校验的目录、文件名或提示。</param>
    /// <returns>单引号包裹的字面量。</returns>
    private static string Quote(string value) => "'" + value.Replace("'", "'\\''") + "'";
}
