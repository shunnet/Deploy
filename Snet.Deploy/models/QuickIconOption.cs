namespace Snet.Deploy;

/// <summary>快捷命令图标选项。使用短名称避免在 Snet 下拉框中截断内部枚举标识。</summary>
/// <param name="Kind">存储的图标标识。</param>
/// <param name="Label">界面显示的本地化名称。</param>
internal sealed record QuickIconOption(string Kind, string Label)
{
    /// <summary>创建本地化选项，仅保存真实图标名。</summary>
    /// <returns>当前语言的全部可用图标。</returns>
    internal static QuickIconOption[] Create() =>
    [
        new("Console", Translate("命令台", "Console")), new("Server", Translate("服务器", "Server")),
        new("Memory", "CPU"), new("Chip", "GPU"), new("Harddisk", Translate("磁盘", "Disk")),
        new("LanConnect", Translate("网络", "Network")), new("CubeOutline", ".NET"),
        new("PackageVariantClosed", Translate("部署包", "Package")), new("FolderOpenOutline", Translate("目录", "Folder")),
        new("CogOutline", Translate("设置", "Settings")), new("HeartPulse", Translate("健康", "Health")),
        new("History", Translate("历史", "History")), new("Refresh", Translate("刷新", "Refresh")),
        new("PowerPlug", Translate("连接", "Connect")), new("Flash", Translate("快捷", "Quick")),
        new("StarOutline", Translate("收藏", "Star"))
    ];
}
