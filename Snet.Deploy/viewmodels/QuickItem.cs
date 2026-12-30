namespace Snet.Deploy;

/// <summary>虚拟化命令列表中的文件夹或单条命令，避免为每个分组创建独立滚动区。</summary>
/// <param name="Group">文件夹名称。</param>
/// <param name="Command">为空时表示文件夹行。</param>
/// <param name="Count">组内可见数量。</param>
/// <param name="Collapsed">文件夹是否折叠。</param>
internal sealed record QuickItem(string Group, QuickCommand? Command, int Count = 0, bool Collapsed = false)
{
    /// <summary>行标题。</summary>
    public string Label => Command?.Name ?? $"{Group}  ·  {Count}";

    /// <summary>主题图标，文件夹显示展开状态。</summary>
    public string Icon => Command?.Icon ?? (Collapsed ? "FolderOutline" : "FolderOpenOutline");

    /// <summary>悬浮提示。</summary>
    public string Hint => Command?.Hint ?? Group;

    /// <summary>是否显示条目操作菜单。</summary>
    public bool IsCommand => Command != null;

    /// <summary>收藏标识。</summary>
    public bool Favorite => Command?.Favorite == true;
}
