namespace Snet.Deploy;

/// <summary>菜单项与执行命令。</summary>
/// <param name="Glyph">图标标识。</param>
/// <param name="Title">操作名称。</param>
/// <param name="Command">操作命令。</param>
internal sealed record MenuAction(string Glyph, string Title, IAsyncRelayCommand Command);
