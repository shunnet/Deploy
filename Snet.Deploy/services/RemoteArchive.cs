using System.Text;

namespace Snet.Deploy;

/// <summary>远端解压的格式识别、目标目录约束和 SSH 脚本协议。</summary>
internal static class RemoteArchive
{
    // 复合扩展名必须先于单文件压缩格式匹配。
    static readonly string[] suffixes =
    [
        ".tar.gz", ".tar.bz2", ".tar.xz", ".tar.lzma", ".tar.zst",
        ".tgz", ".tbz2", ".tbz", ".txz", ".tzst", ".tar",
        ".zip", ".rar", ".7z", ".gz", ".bz2", ".xz", ".lzma", ".zst"
    ];

    /// <summary>按 Ubuntu 原文件名推荐同级目录，未识别的文件返回空。</summary>
    /// <param name="name">不含父路径的文件名。</param>
    /// <returns>移除完整后缀后的目录名称，特殊名称使用安全的默认值。</returns>
    internal static string? FolderName(string name)
    {
        foreach (var suffix in suffixes)
        {
            if (!name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                continue;
            var stem = name[..^suffix.Length];
            return string.IsNullOrWhiteSpace(stem) || stem is "." or ".." ? "archive" : stem;
        }
        return null;
    }

    /// <summary>验证源与目标为同级条目，路径只以 Base64 数据传递，始终使用登录用户权限。</summary>
    /// <param name="path">待解压文件的绝对路径。</param>
    /// <param name="destination">尚未创建的同级目录路径。</param>
    /// <returns>可通过已验证 SSH 通道运行的解压脚本。</returns>
    internal static string Command(string path, string destination)
    {
        path = RemotePath.Normalize(path);
        destination = RemotePath.Normalize(destination);
        if (path == destination || RemotePath.Parent(path) != RemotePath.Parent(destination) ||
            !RemotePath.CanModify(path) || !RemotePath.CanModify(destination) ||
            FolderName(path[(path.LastIndexOf('/') + 1)..]) == null)
            throw new InvalidDataException(App.Translate("SelectSupportedArchiveNewFolderSame"));
        var source = Convert.ToBase64String(Encoding.UTF8.GetBytes(path));
        var output = Convert.ToBase64String(Encoding.UTF8.GetBytes(destination));
        return Remote.Script("file-extract", $"encoded_path='{source}'\nencoded_destination='{output}'\n");
    }

    /// <summary>只接受明确的完成标记，按服务器返回的固定状态码提示用户。</summary>
    /// <param name="result">解压脚本的标准输出。</param>
    internal static void CheckResult(string result)
    {
        if (result == "SNET_EXTRACTED")
            return;
        throw new IOException(result switch
        {
            "SNET_EXISTS" => App.Translate("DestinationAlreadyExistsChooseAnotherFolder"),
            "SNET_DENIED" => App.Translate("CheckArchiveReadFolderWritePermissions"),
            "SNET_NO_PYTHON" => App.Translate("InstallPython3UbuntuExtractArchives"),
            "SNET_NO_LIBARCHIVE" => App.Translate("FormatRequiresLibarchiveUbuntuInstallLibarchive"),
            "SNET_UNSAFE" => App.Translate("ExtractionStoppedDueUnsafePathLink"),
            "SNET_DUPLICATE" => App.Translate("DuplicateOrConflictingEntriesArchive"),
            "SNET_LIMIT" => App.Translate("InsufficientSpaceOrExtractionLimitReached"),
            "SNET_INVALID" => App.Translate("DamagedEncryptedOrUnsupportedArchive"),
            "SNET_CHANGED" => App.Translate("SourceFileChangedRefreshFolderRetry"),
            _ => App.Translate("CouldNotConfirmExtractionRefreshFolder")
        });
    }
}
