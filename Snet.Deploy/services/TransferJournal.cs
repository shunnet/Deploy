using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Snet.Deploy;

/// <summary>每个传输任务保存一份独立的续传记录，限定原 Windows 账户和 SSH 连接身份读取。</summary>
internal sealed class TransferJournal
{
    // 在分配解密缓冲区之前拦截损坏或异常膨胀的单项记录，文件内容始终留在传输两端。
    const int MaxRecordBytes = 64 * 1024 * 1024;
    readonly string identity;
    readonly string directory;

    /// <summary>仅保留目录历史共用的主机身份摘要，不持有服务器对象或连接凭据。</summary>
    /// <param name="target">已确认主机指纹、端口和登录账户的服务器。</param>
    /// <param name="root">配置根目录，默认使用程序目录下的 config，测试时可指定隔离目录。</param>
    public TransferJournal(Target target, string? root = null)
    {
        identity = Path.GetFileNameWithoutExtension(DirectoryHistory.StorePath(target));
        directory = Path.Combine(root ?? Config.Root, "files", "transfers", identity);
    }

    /// <summary>以相同目录内的临时文件原子替换单个断点，写入失败时保留之前的记录。</summary>
    /// <param name="item">已停止修改或由传输线程独占的任务快照。</param>
    public void Save(TransferCheckpoint item)
    {
        Validate(item, item.Id);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(item);
        byte[] encrypted;
        try
        {
            CheckLength(bytes.Length);
            encrypted = ProtectedData.Protect(bytes, Entropy(item.Id), DataProtectionScope.CurrentUser);
        }
        finally { CryptographicOperations.ZeroMemory(bytes); }
        CheckLength(encrypted.Length);

        Directory.CreateDirectory(directory);
        TransferStore.RejectLinks(directory);
        var file = Path.Combine(directory, $"{item.Id:N}.bin");
        var temporary = file + $".{Guid.NewGuid():N}.tmp";
        try
        {
            using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                output.Write(encrypted);
                output.Flush(true);
            }
            File.Move(temporary, file, true);
        }
        finally { File.Delete(temporary); }
    }

    /// <summary>按任务标识移除本机断点，不访问源文件、接收端或同批其他任务。</summary>
    /// <param name="id">已完成或被用户移除的任务标识。</param>
    public void Remove(Guid id)
    {
        if (!Directory.Exists(directory))
            return;
        TransferStore.RejectLinks(directory);
        File.Delete(Path.Combine(directory, $"{id:N}.bin"));
    }

    /// <summary>按批次恢复任务。逐个隔离损坏的记录，保留原文件供用户排查。</summary>
    /// <param name="warning">单项无法读取时接收不含文件路径和凭据的提示。</param>
    /// <returns>同一批按原始队列顺序排列的有效记录。</returns>
    public IReadOnlyList<TransferCheckpoint> Load(Action<string> warning)
    {
        if (!Directory.Exists(directory))
            return [];
        TransferStore.RejectLinks(directory);
        var tasks = new List<TransferCheckpoint>();
        foreach (var file in new DirectoryInfo(directory).EnumerateFiles("*.bin").OrderBy(file => file.LastWriteTimeUtc))
        {
            try
            {
                if (!Guid.TryParseExact(Path.GetFileNameWithoutExtension(file.Name), "N", out var id))
                    throw new InvalidDataException();
                tasks.Add(Read(file.FullName, id));
            }
            catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException
                or CryptographicException or JsonException)
            {
                warning(Translate("一条续传记录无法读取，已保留原记录。请检查文件或使用原 Windows 账户。",
                    "One transfer record could not be read and was kept. Check the file or use the original Windows account."));
            }
        }
        return tasks.GroupBy(item => item.BatchId).SelectMany(batch => batch.OrderBy(item => item.Order)).ToArray();
    }

    /// <summary>在同一只读句柄上检查长度和读取密文，允许并发保存原子替换路径。</summary>
    /// <param name="file">当前主机专属目录内的记录路径。</param>
    /// <param name="id">由文件名解析的任务标识。</param>
    /// <returns>已通过身份和基本字段校验的任务快照。</returns>
    TransferCheckpoint Read(string file, Guid id)
    {
        TransferStore.RejectLinks(file);
        using var input = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        CheckLength(input.Length);
        var encrypted = new byte[(int)input.Length];
        input.ReadExactly(encrypted);
        var bytes = ProtectedData.Unprotect(encrypted, Entropy(id), DataProtectionScope.CurrentUser);
        try
        {
            var item = JsonSerializer.Deserialize<TransferCheckpoint>(bytes) ?? throw new InvalidDataException();
            Validate(item, id);
            return item;
        }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }

    /// <summary>将断点绑定到主机身份和任务，防止复制到另一主机目录或改名后被误用。</summary>
    /// <param name="id">当前队列项标识。</param>
    /// <returns>DPAPI 使用的附加熵。</returns>
    byte[] Entropy(Guid id) => Encoding.UTF8.GetBytes($"{identity}/{id:N}");

    /// <summary>限制单条记录的内存用量，阻止空记录进入解密流程。</summary>
    /// <param name="length">要处理的字节数。</param>
    static void CheckLength(long length)
    {
        if (length is <= 0 or > MaxRecordBytes)
            throw new InvalidDataException(Translate("续传记录为空或过大。", "Empty or oversized transfer record."));
    }

    /// <summary>校验队列及进度字段，传输时再核对实际路径和两端文件状态。</summary>
    /// <param name="item">保存或恢复的任务快照。</param>
    /// <param name="id">预期的任务标识。</param>
    static void Validate(TransferCheckpoint item, Guid id)
    {
        if (id == Guid.Empty || id != item.Id || item.BatchId == Guid.Empty || item.Order < 0 ||
            string.IsNullOrWhiteSpace(item.Source) || string.IsNullOrWhiteSpace(item.Destination) ||
            item.Directories == null || item.Directories.Any(string.IsNullOrWhiteSpace) ||
            item.Files == null || item.Files.Any(pair => string.IsNullOrWhiteSpace(pair.Key) || pair.Value == null) ||
            item.Progress is { } progress && (progress.Completed < 0 || progress.Completed > progress.Total))
            throw new InvalidDataException(Translate("续传记录无效。", "Invalid transfer record."));
    }
}
