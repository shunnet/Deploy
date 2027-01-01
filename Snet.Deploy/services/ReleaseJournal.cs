using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Snet.Deploy;

/// <summary>发布计划只写一次，后续仅原子替换当前包的检查点。文件绑定 Windows 用户及发布单，避免跨任务误用。</summary>
/// <param name="root">隔离测试目录，默认使用程序根目录下的 config。</param>
internal sealed class ReleaseJournal(string? root = null)
{
    readonly string folder = Path.GetFullPath(Path.Combine(root ?? Config.Root, "deployments"));
    const int MaxLength = 16 * 1024 * 1024;

    /// <summary>先将完整任务范围落盘，再允许第一台机器开始工作。</summary>
    /// <param name="plan">包含尚未派发主机的任务快照。</param>
    /// <returns>完成持久化的任务。</returns>
    internal Task CreateAsync(ReleaseRun plan) => Task.Run(() =>
    {
        if (plan.Tasks.Length == 0)
            throw new InvalidDataException();
        string path = Path.Combine(folder, plan.Id.ToString("N"));
        // 先核对已有祖先，禁止在重解析点指向的位置创建发布单或上级目录。
        var parent = new DirectoryInfo(path);
        while (!parent.Exists)
            parent = parent.Parent ?? throw new DirectoryNotFoundException(path);
        TransferStore.RejectLinks(parent.FullName);
        if (Directory.Exists(path))
            throw new InvalidDataException();
        Directory.CreateDirectory(path);
        TransferStore.RejectLinks(path);

        // 计划最后发布。每个位置必须始终有独立记录，缺失时不能回退到最初的待执行状态。
        for (int index = 0; index < plan.Tasks.Length; index++)
            Write(path, index.ToString("x"), plan.Tasks[index], false);
        Write(path, "plan", plan, false);
    });

    /// <summary>每个任务单独使用持久化状态，不随批次内其他主机的完成顺序改变。</summary>
    /// <param name="id">发布单标识。</param>
    /// <param name="index">计划中的原始序号。</param>
    /// <param name="item">不可变的新检查点。</param>
    /// <returns>原子写入任务；已发生的远程结果不会因取消而丢失。</returns>
    internal Task SaveAsync(Guid id, int index, ReleaseTask item) =>
        Task.Run(() => Write(Path.Combine(folder, id.ToString("N")), index.ToString("x"), item, true));

    /// <summary>从本地获取最近的发布单。损坏或非当前账户的记录不参与自动重试。</summary>
    /// <param name="token">关闭窗口时中止剩余读取。</param>
    /// <returns>按创建时间倒序的记录及无法核验的数量。</returns>
    internal Task<(ReleaseRun[] Runs, int Invalid)> ReadAsync(CancellationToken token) => Task.Run(() =>
    {
        List<ReleaseRun> plans = [];
        int invalid = 0;
        if (!Directory.Exists(folder)) return (plans.ToArray(), invalid);
        TransferStore.RejectLinks(folder);
        foreach (var dir in new DirectoryInfo(folder).EnumerateDirectories()
                     .Where(d => Guid.TryParseExact(d.Name, "N", out _)).OrderByDescending(d => d.CreationTimeUtc).Take(100))
        {
            token.ThrowIfCancellationRequested();
            try
            {
                TransferStore.RejectLinks(dir.FullName);
                var run = Read<ReleaseRun>(dir.FullName, "plan");
                if (run.Id.ToString("N") != dir.Name || run.Tasks is not { Length: > 0 } || !Enum.IsDefined(run.Mode))
                    throw new InvalidDataException();
                int checkpoints = 0;
                foreach (var entry in dir.EnumerateFiles("*.bin"))
                {
                    token.ThrowIfCancellationRequested();
                    if (entry.Name == "plan.bin") continue;
                    string key = Path.GetFileNameWithoutExtension(entry.Name);
                    if (!int.TryParse(key, System.Globalization.NumberStyles.HexNumber, null, out int index) ||
                        (uint)index >= run.Tasks.Length || entry.Name != index.ToString("x") + ".bin")
                        throw new InvalidDataException();
                    var item = Read<ReleaseTask>(dir.FullName, key);
                    if (item.Server != run.Tasks[index].Server || item.PackageId != run.Tasks[index].PackageId ||
                        item.Settings != run.Tasks[index].Settings || !Enum.IsDefined(item.Stage))
                        throw new InvalidDataException();
                    run.Tasks[index] = item;
                    checkpoints++;
                }
                if (checkpoints != run.Tasks.Length)
                    throw new InvalidDataException();
                // 较新的损坏记录可能已发布相同包，不能据此推断老任务仍可继续。
                plans.Add(run with { HasHistoryGap = invalid > 0 });
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or CryptographicException or
                InvalidDataException or JsonException) { invalid++; }
        }
        return (plans.OrderByDescending(p => p.Started).ToArray(), invalid);
    }, token);

    /// <summary>将本机加密记录绑定到发布单和步骤，防止不同文件相互替换。</summary>
    /// <param name="path">发布单目录。</param>
    /// <param name="name">记录名称。</param>
    /// <returns>当前记录的附加熵。</returns>
    static byte[] Entropy(string path, string name) => Encoding.UTF8.GetBytes($"Snet.Release.1/{Path.GetFileName(path)}/{name}");

    /// <summary>读取定长上限内的记录，解密后立即清理缓冲区。</summary>
    /// <typeparam name="T">记录类型。</typeparam>
    /// <param name="path">发布单目录。</param>
    /// <param name="name">计划或步骤名。</param>
    /// <returns>解密后的记录。</returns>
    static T Read<T>(string path, string name)
    {
        string file = Path.Combine(path, name + ".bin");
        TransferStore.RejectLinks(file);
        // 查看历史的短时读取不应阻止正在发布的任务原子替换其检查点。
        using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        if (stream.Length is <= 0 or > MaxLength) throw new InvalidDataException();
        byte[] bytes = new byte[stream.Length];
        stream.ReadExactly(bytes);
        var plain = ProtectedData.Unprotect(bytes, Entropy(path, name), DataProtectionScope.CurrentUser);
        try { return JsonSerializer.Deserialize<T>(plain) ?? throw new InvalidDataException(); }
        finally { CryptographicOperations.ZeroMemory(plain); }
    }

    /// <summary>在同一文件系统先刷盘再改名，保留写入失败前的原检查点。</summary>
    /// <typeparam name="T">记录类型。</typeparam>
    /// <param name="path">已创建的发布单目录。</param>
    /// <param name="name">计划或步骤名。</param>
    /// <param name="item">最小必要的持久化数据。</param>
    /// <param name="overwrite">是否替换已有步骤。</param>
    static void Write<T>(string path, string name, T item, bool overwrite)
    {
        string file = Path.Combine(path, name + ".bin");
        if (overwrite)
            TransferStore.RejectLinks(file);
        else
            TransferStore.RejectLinks(path);
        // 初次建立的逐项记录尚未对外发布，直接排他创建，避免额外的临时文件和重命名。
        bool atomic = overwrite || name == "plan";
        string temporary = atomic ? file + "." + Guid.NewGuid().ToString("N") + ".tmp" : file;
        var plain = JsonSerializer.SerializeToUtf8Bytes(item);
        try
        {
            var bytes = ProtectedData.Protect(plain, Entropy(path, name), DataProtectionScope.CurrentUser);
            if (bytes.Length > MaxLength) throw new InvalidDataException();
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(bytes);
                stream.Flush(true);
            }
            if (atomic)
                File.Move(temporary, file, overwrite);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plain);
            if (atomic)
                File.Delete(temporary);
        }
    }
}
