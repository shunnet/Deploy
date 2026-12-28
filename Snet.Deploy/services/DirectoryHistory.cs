using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Snet.Deploy;

/// <summary>按服务器、用户和已核验指纹保存目录偏好与上传目标，不记录本机路径原文或凭据。</summary>
internal sealed class DirectoryHistory
{
    const int UploadLimit = 500;

    /// <summary>用户收藏的路径。</summary>
    public List<string> Stars { get; init; } = [];

    /// <summary>最近成功打开的十二个目录。</summary>
    public List<string> Recent { get; init; } = [];

    /// <summary>本机绝对路径摘要对应的最后上传目录，按成功时间从旧到新排列。</summary>
    [JsonInclude]
    private OrderedDictionary<string, string> Uploads { get; init; } = new(StringComparer.Ordinal);

    /// <summary>用与传输一致的本机路径规则生成大小写无关的摘要，无须文件当前仍存在。</summary>
    /// <param name="source">本机文件或文件夹绝对路径。</param>
    /// <returns>标准化路径的 SHA256 十六进制摘要，非法路径返回空。</returns>
    static string? UploadKey(string source)
    {
        try
        {
            var path = TransferStore.LocalPath(source);
            if (Path.GetFileName(path).Length == 0 || path.Any(char.IsControl) || path.AsSpan().ContainsAny("*?\"<>|"))
                return null;
            return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(path.ToUpperInvariant())));
        }
        catch (Exception error) when (error is InvalidDataException or ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    /// <summary>记录成功上传的目标目录，重传后更新顺序。由调用方与目录偏好一起保存。</summary>
    /// <param name="source">本机上传来源的绝对路径。</param>
    /// <param name="directory">成功上传到的 Ubuntu 绝对目录。</param>
    public void RecordUpload(string source, string directory)
    {
        var key = UploadKey(source) ?? throw new InvalidDataException(Translate("请选择本机绝对路径。", "Select an absolute local path."));
        var destination = RemotePath.Normalize(directory);
        Uploads.Remove(key);
        Uploads.Add(key, destination);
        if (Uploads.Count > UploadLimit)
            Uploads.RemoveAt(0);
    }

    /// <summary>查询上次成功上传的目录，查看历史不会改变淘汰顺序。</summary>
    /// <param name="source">本机文件或目录的绝对路径。</param>
    /// <returns>规范化的 Ubuntu 目录，路径无效或没有成功记录时返回空。</returns>
    public string? FindUpload(string source) =>
        UploadKey(source) is { } key && Uploads.TryGetValue(key, out var directory) ? directory : null;

    /// <summary>区分不同主机、端口、用户和指纹，避免重用旧主机的目录。</summary>
    /// <param name="target">已验证的连接。</param>
    /// <returns>应用配置目录下的文件名。</returns>
    public static string StorePath(Target target)
    {
        var key = $"{target.User}@{target.Host}:{target.Port}\n{target.Pin}";
        return Path.Combine(Config.Root, "files", Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key))) + ".json");
    }

    /// <summary>加载当前用户的目录偏好，过滤手工修改后不合法的条目。</summary>
    /// <param name="file">本地 JSON 路径。</param>
    /// <returns>去重后的目录偏好。</returns>
    public static DirectoryHistory Load(string file)
    {
        if (!File.Exists(file))
            return new();
        var saved = JsonSerializer.Deserialize<DirectoryHistory>(File.ReadAllText(file)) ?? new();
        static string? Valid(string path)
        {
            try { return RemotePath.Normalize(path); }
            catch (InvalidDataException) { return null; }
        }
        var history = new DirectoryHistory
        {
            Stars = (saved.Stars ?? []).Select(Valid).OfType<string>().Distinct().ToList(),
            Recent = (saved.Recent ?? []).Select(Valid).OfType<string>().Distinct().Take(12).ToList()
        };
        foreach (var (key, directory) in (saved.Uploads ?? []).TakeLast(UploadLimit))
            if (key.Length == 64 && key.All(char.IsAsciiHexDigit) && Valid(directory) is { } normalized)
                history.Uploads[key.ToUpperInvariant()] = normalized;
        return history;
    }

    /// <summary>同目录临时文件写完后再替换，错误由界面显示。</summary>
    /// <param name="file">目录偏好的目标路径。</param>
    public void Save(string file)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        var temp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temp, JsonSerializer.Serialize(this));
            File.Move(temp, file, true);
        }
        finally
        {
            File.Delete(temp);
        }
    }
}
