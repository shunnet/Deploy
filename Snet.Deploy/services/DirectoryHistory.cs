using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Snet.Deploy;

/// <summary>按服务器、用户和已核验指纹保存目录偏好与上传目标，不记录本机路径原文或凭据。</summary>
internal sealed class DirectoryHistory
{
    const int UploadLimit = 500;
    static readonly Dictionary<string, Task> pending = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>此 SSH 身份上次选择的磁盘侧栏，旧配置和未知值默认显示磁盘。</summary>
    public string SidebarMode
    {
        get;
        set => field = IsSidebarMode(value) ? value : "disks";
    } = "disks";

    /// <summary>仅接受侧栏显示方式，不将导航命令或路径当作视图偏好。</summary>
    /// <param name="value">与显示语言无关的侧栏标识。</param>
    /// <returns>磁盘、目录树、收藏或最近访问返回真。</returns>
    internal static bool IsSidebarMode(string? value) => value is "disks" or "tree" or "stars" or "recent";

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

    /// <summary>排在同一服务器之前提交的保存请求之后读取，切回文件页时不会读到旧快照。</summary>
    /// <param name="file">本地 JSON 路径。</param>
    /// <returns>在后台读取并筛选的目录偏好。</returns>
    public static Task<DirectoryHistory> LoadAsync(string file) => QueueAsync(file, ReadAsync);

    /// <summary>在调用线程冻结可变集合，后台按提交顺序保存。调用返回后可以继续浏览和修改收藏。</summary>
    /// <param name="file">目录偏好的目标路径。</param>
    /// <returns>当前快照完成原子替换的任务。</returns>
    public Task SaveAsync(string file)
    {
        var snapshot = new DirectoryHistory
        {
            SidebarMode = SidebarMode,
            Stars = [.. Stars],
            Recent = [.. Recent],
            Uploads = new(Uploads, StringComparer.Ordinal)
        };
        return QueueAsync(file, snapshot.WriteAsync);
    }

    /// <summary>以完整路径在实例间串行读写。只在更新队尾时持锁，单次错误不阻断后续请求。</summary>
    /// <typeparam name="T">当前读写操作的返回类型。</typeparam>
    /// <param name="file">用来区分不同主机偏好的文件路径。</param>
    /// <param name="operation">在后台执行的读写动作。</param>
    /// <returns>当前动作的结果或其自身的异常。</returns>
    static async Task<T> QueueAsync<T>(string file, Func<string, Task<T>> operation)
    {
        var path = Path.GetFullPath(file);
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task previous;
        lock (pending)
        {
            previous = pending.GetValueOrDefault(path, Task.CompletedTask);
            pending[path] = done.Task;
        }
        try
        {
            // 队列空闲时也从后台开始，避免在 UI 线程检查目录、打开文件或解析 JSON。
            await previous.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
            return await operation(path).ConfigureAwait(false);
        }
        finally
        {
            lock (pending)
            {
                if (pending[path] == done.Task)
                    pending.Remove(path);
            }
            done.SetResult();
        }
    }

    /// <summary>加载当前用户的目录偏好，过滤手工修改后不合法的条目。</summary>
    /// <param name="file">本地 JSON 路径。</param>
    /// <returns>去重后的目录偏好。</returns>
    static async Task<DirectoryHistory> ReadAsync(string file)
    {
        if (!File.Exists(file))
            return new();
        var saved = JsonSerializer.Deserialize<DirectoryHistory>(await File.ReadAllTextAsync(file).ConfigureAwait(false)) ?? new();
        static string? Valid(string path)
        {
            try { return RemotePath.Normalize(path); }
            catch (InvalidDataException) { return null; }
        }
        var history = new DirectoryHistory
        {
            SidebarMode = saved.SidebarMode,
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
    /// <returns>成功替换完成后返回真。</returns>
    async Task<bool> WriteAsync(string file)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        var temp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.Asynchronous))
                await JsonSerializer.SerializeAsync(output, this).ConfigureAwait(false);
            File.Move(temp, file, true);
            return true;
        }
        finally
        {
            File.Delete(temp);
        }
    }
}
