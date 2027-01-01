namespace Snet.Deploy;

/// <summary>单机和批量诊断的只读结论，不持有目标、请求、凭据或原始响应。</summary>
/// <param name="Passed">服务、运行环境和已配置的检查全部通过时为真。GPU 仅作提示。</param>
/// <param name="Text">只包含约定字段和本地化排查建议的脱敏报告。</param>
internal sealed record ServiceDiagnosticReport(bool Passed, string Text);
