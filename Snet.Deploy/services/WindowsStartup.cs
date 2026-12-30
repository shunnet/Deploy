using Microsoft.Win32;

namespace Snet.Deploy;

/// <summary>仅管理当前用户、当前程序目录的 Windows 登录启动项。启动命令始终由本机路径构造。</summary>
internal sealed class WindowsStartup
{
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    readonly string name;
    readonly string executable;

    /// <summary>绑定本机程序，独立版和依赖版均使用发布目录下的应用宿主。</summary>
    /// <param name="directory">当前工作台所在目录。</param>
    internal WindowsStartup(string directory)
    {
        name = DesktopInstance.NameFor(directory);
        executable = Path.Combine(Path.GetFullPath(directory), "Snet.Deploy.exe");
    }

    /// <summary>启动命令只包含带引号的本机可执行文件，不拼接导入内容和启动参数。</summary>
    internal string Command => $"\"{executable}\"";

    /// <summary>只读核对本机登记值，恢复备份不会新增、删除或改写启动项。</summary>
    /// <returns>启动项存在且指向当前目录时返回真。</returns>
    internal bool IsEnabled()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey);
        return key?.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames) is string command &&
            command.Equals(Command, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>明确修改开关时登记或取消登录启动，保留同名但指向其他目标的外部设置。</summary>
    /// <param name="enabled">是否为当前程序启用登录启动。</param>
    internal void SetEnabled(bool enabled)
    {
        if (enabled && (!File.Exists(executable) || Command.Length > 260))
            throw new InvalidOperationException(Translate("请检查 Snet.Deploy.exe 是否存在且路径未超长。",
                "Check that Snet.Deploy.exe exists and its path is not too long."));
        using var key = enabled ? Registry.CurrentUser.CreateSubKey(RunKey) : Registry.CurrentUser.OpenSubKey(RunKey, true);
        if (key == null)
            return;
        var existing = key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
        if (existing != null && !Command.Equals(existing as string, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(Translate("同名启动项已被占用。", "The startup entry belongs to another command."));
        if (enabled)
            key.SetValue(name, Command, RegistryValueKind.String);
        else if (existing != null)
            key.DeleteValue(name, false);
    }
}
