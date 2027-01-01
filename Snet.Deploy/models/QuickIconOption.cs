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
        new("Console", App.Translate("Console")), new("Server", App.Translate("Server")),
        new("Memory", "CPU"), new("Chip", "GPU"), new("Harddisk", App.Translate("Disk")),
        new("LanConnect", App.Translate("网络")), new("CubeOutline", ".NET"),
        new("PackageVariantClosed", App.Translate("Package")), new("FolderOpenOutline", App.Translate("目录")),
        new("CogOutline", App.Translate("设置")), new("HeartPulse", App.Translate("健康")),
        new("History", App.Translate("历史")), new("Refresh", App.Translate("刷新")),
        new("PowerPlug", App.Translate("连接")), new("Flash", App.Translate("快捷")),
        new("StarOutline", App.Translate("Star"))
    ];
}
