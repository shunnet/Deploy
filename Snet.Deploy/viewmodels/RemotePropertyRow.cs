using MaterialDesignThemes.Wpf;

namespace Snet.Deploy;

/// <summary>远端条目的单个只读属性，在窗口与复制文本之间共享标题和值。</summary>
/// <param name="Icon">属性图标。</param>
/// <param name="Label">本地化的属性名称。</param>
/// <param name="Value">当前目录快照中的显示值。</param>
internal sealed record RemotePropertyRow(PackIconKind Icon, string Label, string Value);
