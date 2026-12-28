using System.Windows;
using MaterialDesignThemes.Wpf;

namespace Snet.Deploy;

/// <summary>目录树、收藏或最近访问列表中的跳转项。</summary>
/// <param name="Path">实际跳转的绝对路径。</param>
/// <param name="Label">目录名称或完整路径。</param>
/// <param name="Icon">表示路径层级或类别的图标。</param>
/// <param name="Indent">嵌套层级对应的左侧留白。</param>
/// <param name="Current">是否标记为当前目录。</param>
internal sealed record DirectoryShortcut(string Path, string Label, PackIconKind Icon, Thickness Indent, bool Current);
