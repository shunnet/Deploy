namespace Snet.Deploy;

/// <summary>确认界面与执行器共用的工作项，仅在本次会话保留。</summary>
/// <param name="Host">主界面中原始服务器引用。</param>
/// <param name="Task">本项操作。</param>
/// <param name="PackageName">所选部署包名称。</param>
/// <param name="Command">实际执行内容的可读预览。</param>
/// <param name="SkipReason">不能执行时的原因。</param>
/// <param name="RequiresConfirmation">是否必须先向用户展示执行目标和内容。</param>
internal sealed record MaintenanceStep(Target Host, MaintenanceTask Task, string PackageName, string Command,
    string SkipReason, bool RequiresConfirmation)
{
    /// <summary>已合并服务器专属配置的独立执行副本。</summary>
    internal Target Target { get; init; } = Host with { };

    /// <summary>冻结的命令模板，禁止确认后重新从配置文件取值。</summary>
    internal QuickCommand? Template { get; init; }

    /// <summary>只读准备阶段取得的远端版本，执行前再次核实。</summary>
    internal string Version { get; init; } = "";
}
