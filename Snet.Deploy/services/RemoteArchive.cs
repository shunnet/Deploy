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
            throw new InvalidDataException(Translate("请选择支持的压缩包和同级新目录。",
                "Select a supported archive and a new folder in the same directory."));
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
            "SNET_EXISTS" => Translate("目标已存在，请换一个文件夹名称。", "Destination already exists. Choose another folder name."),
            "SNET_DENIED" => Translate("请检查压缩包读取权限和当前目录写入权限。", "Check archive read and folder write permissions."),
            "SNET_NO_PYTHON" => Translate("解压需要在 Ubuntu 上安装 Python 3。", "Install Python 3 on Ubuntu to extract archives."),
            "SNET_NO_LIBARCHIVE" => Translate("此格式需要 Ubuntu 的 libarchive。请安装 libarchive-tools 后重试。",
                "This format requires libarchive on Ubuntu. Install libarchive-tools and retry."),
            "SNET_UNSAFE" => Translate("压缩包包含不安全路径、链接或特殊文件，已终止解压。", "Extraction stopped due to an unsafe path, link or special file."),
            "SNET_DUPLICATE" => Translate("压缩包内有重名或冲突的条目。", "Duplicate or conflicting entries in the archive."),
            "SNET_LIMIT" => Translate("空间不足或压缩包超过解压限制。", "Insufficient space or extraction limit reached."),
            "SNET_INVALID" => Translate("压缩包损坏、已加密或压缩方式不受支持。", "Damaged, encrypted or unsupported archive."),
            "SNET_CHANGED" => Translate("源文件已变动，请刷新目录后重试。", "Source file changed. Refresh the folder and retry."),
            _ => Translate("无法确认解压结果，请刷新目录检查。", "Could not confirm extraction. Refresh the folder to check.")
        });
    }
}
