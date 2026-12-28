namespace Snet.Deploy;

/// <summary>按部署包保存本次实际执行的检查，保留原始错误及尚未执行的步骤。</summary>
/// <param name="Name">部署包名称。</param>
/// <param name="Unit">systemd 服务文件名。</param>
/// <param name="IsZip">来源是否为预先发布的压缩包。</param>
/// <param name="SourceChecked">本地检查是否通过。</param>
/// <param name="Runtime">核对过的运行框架，离线时仅为包配置的目标框架。</param>
/// <param name="RemoteResult">远程检查成功后的输出，未完成时为空引用。</param>
/// <param name="Error">失败时的原始错误信息，保留换行和路径。</param>
internal sealed record PreflightResult(string Name, string Unit, bool IsZip, bool SourceChecked, string Runtime,
    string? RemoteResult = null, string? Error = null)
{
    /// <summary>演示模式只展示包配置，不冒充实际的远程检查。</summary>
    public bool IsPreview => Error == null && RemoteResult == null;

    /// <summary>只有本地校验和远程命令均成功才显示通过。</summary>
    public bool Passed => SourceChecked && RemoteResult != null && Error == null;

    /// <summary>存在错误时显示原始诊断。</summary>
    public bool Failed => Error != null;

    /// <summary>标题栏的本地化检查结论。</summary>
    public string Status => IsPreview ? Translate("离线预览", "Offline preview")
        : Passed ? Translate("通过", "Passed") : Translate("未通过", "Failed");

    /// <summary>发布来源及核验状态，预览只说明已配置的来源类型。</summary>
    public string SourceText => (IsZip ? Translate("ZIP 压缩包", "ZIP archive") : Translate("本地项目", "Local project")) +
        (SourceChecked ? Translate(" · 路径和发布来源已验证", " · Path and source verified") : "");

    /// <summary>项目在发布后还需要再次确认实际框架。</summary>
    public string RuntimeText => Runtime.Length > 0 && !IsZip && !IsPreview
        ? Runtime + Translate(" · 发布后再次核对", " · Will be checked again after publishing") : Runtime;

    /// <summary>仅翻译部署脚本的标准成功输出，保留其他诊断原文。</summary>
    public string RemoteText => RemoteResult switch
    {
        null => "",
        "架构、运行时、服务名和目录检查通过 / Architecture, runtime, unit and directory checked" =>
            Translate("架构、运行时、服务名和目录检查通过", "Architecture, runtime, unit and directory checked"),
        _ => RemoteResult
    };

    /// <summary>供复制使用的完整分组结果，错误内容不参与拆行或翻译。</summary>
    public string Report => string.Join("\n", new[] { $"{Name} · {Unit} · {Status}", SourceText, RuntimeText, RemoteText, Error }
        .Where(line => !string.IsNullOrEmpty(line)));
}
