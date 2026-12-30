namespace Snet.Deploy;

/// <summary>独立于服务器的本机来源检查。只缓存本轮目录中已验证的文件元数据，实际部署仍重新校验。</summary>
/// <param name="package">来源路径、入口和框架都固定的包快照。</param>
internal sealed class PackageSourceProbe(PackageProfile package)
{
    (long Length, DateTime Written, DateTime Created)? stamp;
    bool missing;

    /// <summary>只在来源出现或变化时解析文件。临时占用等读取失败留待下一轮重试。</summary>
    /// <param name="token">目录替换、切换语言或关闭工作台时取消。</param>
    /// <returns>变化后的诊断与自动版本提示，无变化时返回空。</returns>
    internal (string Problem, string Version)? Inspect(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        try
        {
            var settings = package.Settings;
            if (!SourceInfo.IsLocalPath(settings.Source))
                throw new InvalidDataException(Translate("请选择本机项目或 ZIP 的绝对路径", "Use a local absolute .csproj or ZIP path"));
            var file = new FileInfo(settings.Source);
            if (!file.Exists)
            {
                stamp = null;
                if (missing)
                    return null;
                missing = true;
                return (Translate("项目或 ZIP 不存在或无法访问", "Project or ZIP missing or inaccessible"), "");
            }

            missing = false;
            var current = (file.Length, file.LastWriteTimeUtc, file.CreationTimeUtc);
            if (current == stamp)
                return null;
            var target = settings with { Name = package.Name, Project = "Package", Host = "localhost" };
            // 文件内容损坏时等元数据变化再解析，避免每轮反复遍历同一个大压缩包。
            stamp = current;
            SourceInfo.CheckPrerequisites(target, token);
            token.ThrowIfCancellationRequested();
            var version = settings.ReleaseVersion == "" ? SourceInfo.VersionHint(settings) : "";
            return ("", version);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            if (error is not (InvalidDataException or System.Xml.XmlException or System.Text.Json.JsonException))
                stamp = null;
            missing = false;
            return (SourceInfo.FailureDetail(package.Settings, error), "");
        }
    }

    /// <summary>在副本上核对新路径。保留原 ID、入口、版本、启动选项和所有服务器关联。</summary>
    /// <param name="path">用户重新选择的本机文件。</param>
    /// <param name="token">关闭工作台时停止处理。</param>
    /// <returns>可用于原子保存的部署包副本，失败时不会修改原配置。</returns>
    internal PackageProfile Relocate(string path, CancellationToken token)
    {
        var updated = package with { Settings = package.Settings with { Source = path } };
        var result = new PackageSourceProbe(updated).Inspect(token);
        if (result is { Problem.Length: > 0 } invalid)
            throw new InvalidDataException(invalid.Problem);
        return updated;
    }
}
