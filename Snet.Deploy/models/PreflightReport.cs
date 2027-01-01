namespace Snet.Deploy;

/// <summary>服务预检的瞬时快照。绑定其他部署包时直接复制快照，不预先翻译或拼接报告。</summary>
/// <param name="State">当前预检阶段。</param>
/// <param name="Detail">用户或远端返回的原文，包含换行和诊断路径。</param>
/// <param name="Results">按部署包顺序保存的预检结果。</param>
internal readonly record struct PreflightReport(PreflightState State, string? Detail = null, IReadOnlyList<PreflightResult>? Results = null)
{
    /// <summary>仅在展示或复制时按当前界面语言生成报告，原始诊断保持不变。</summary>
    internal string Text => State switch
    {
        PreflightState.Pending => App.Translate("尚未检查"),
        PreflightState.Checking => TargetState.Checking.Text(),
        PreflightState.Cancelled => TargetState.Cancelled.Text(),
        _ when Results is { Count: > 0 } => string.Join("\n\n", Results.Select(item => item.Report)),
        _ => Detail ?? ""
    };
}
