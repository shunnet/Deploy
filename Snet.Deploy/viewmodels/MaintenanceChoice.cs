namespace Snet.Deploy;

/// <summary>以稳定 ID 绑定显示值，避免同名包或命令选错。</summary>
/// <param name="Id">部署包或命令标识。</param>
/// <param name="Label">本地化显示文本。</param>
internal sealed record MaintenanceChoice(Guid Id, string Label);
