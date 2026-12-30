using MaterialDesignThemes.Wpf;

namespace Snet.Deploy;

/// <summary>扁平化的可回收树行，父节点状态仅根据过滤后的后代计算。</summary>
/// <param name="title">组名或服务器名。</param>
/// <param name="detail">主机说明。</param>
/// <param name="depth">所在层级。</param>
/// <param name="expanded">分组展开状态，设备为空。</param>
/// <param name="selected">已选设备数。</param>
/// <param name="total">该节点全部设备数。</param>
/// <param name="toggle">切换可见目标的勾选状态。</param>
/// <param name="expand">展开或折叠分组。</param>
internal sealed class MaintenanceNode(string title, string detail, int depth, bool? expanded, int selected,
    int total, IRelayCommand toggle, IRelayCommand? expand) : BindNotify
{
    int count = selected;

    /// <summary>项目、组或设备名称。</summary>
    public string Title => title;

    /// <summary>组内选中设备数或设备地址和标签。</summary>
    public string Detail => IsGroup ? $"{count} / {total}" : detail;

    /// <summary>切换当前行的勾选。</summary>
    public IRelayCommand ToggleCommand => toggle;

    /// <summary>仅分组提供折叠操作。</summary>
    public IRelayCommand? ExpandCommand => expand;

    /// <summary>根据选中数量生成三态图标。</summary>
    public PackIconKind CheckIcon => count == 0 ? PackIconKind.CheckboxBlankOutline :
        count == total ? PackIconKind.CheckboxMarked : PackIconKind.MinusBox;

    /// <summary>分组路径最多八层，设备始终比其所属分组多缩进一级。</summary>
    public Thickness Indent => new(depth * 12, 0, 0, 0);

    /// <summary>分组箭头，叶节点隐藏箭头并保留列宽。</summary>
    public PackIconKind Arrow => expanded == true ? PackIconKind.ChevronDown : PackIconKind.ChevronRight;

    /// <summary>沿用服务器列表的项目、可展开目录和设备图标。</summary>
    public PackIconKind Icon => !IsGroup ? PackIconKind.Server : depth == 0 ? PackIconKind.FolderMultipleOutline :
        expanded == true ? PackIconKind.FolderOpenOutline : PackIconKind.FolderOutline;

    /// <summary>可展开的行。</summary>
    public bool IsGroup => expanded.HasValue;

    /// <summary>只刷新受影响节点，不重建列表或丢失滚动位置。</summary>
    /// <param name="delta">当前节点新增或移除的选中数量。</param>
    internal void Adjust(int delta)
    {
        count += delta;
        OnPropertyChanged(nameof(CheckIcon));
        if (IsGroup)
            OnPropertyChanged(nameof(Detail));
    }
}
