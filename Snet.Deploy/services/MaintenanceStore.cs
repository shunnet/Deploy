using System.Text.Json;
using System.Text.Json.Serialization;

namespace Snet.Deploy;

/// <summary>按工作区保存本机运维偏好与最近 100 次脱敏统计，串行提交，避免覆盖其他实例的方案。</summary>
/// <param name="root">程序 config 目录，隔离测试可改用临时目录。</param>
internal sealed class MaintenanceStore(string root)
{
    readonly string settings = Path.Combine(root, "maintenance.json");
    readonly string history = Path.Combine(root, "maintenance", "history.json");
    static readonly JsonSerializerOptions format = new() { Converters = { new JsonStringEnumConverter() }, WriteIndented = true };
    byte[]? revision;

    /// <summary>加载上次保存的偏好，缺失时按安全默认值初始化。</summary>
    /// <returns>校验后的设置与命名方案。</returns>
    internal MaintenancePreferences Read()
    {
        byte[] bytes = ReadBytes(settings);
        var preferences = bytes.Length == 0 ? new MaintenancePreferences()
            : JsonSerializer.Deserialize<MaintenancePreferences>(bytes, format) ?? throw new InvalidDataException();
        preferences.Validate();
        revision = bytes;
        return preferences;
    }

    /// <summary>校验修订版并以原子替换方式提交偏好，拒绝不完整或过期的配置。</summary>
    /// <param name="value">当前设置快照。</param>
    internal void Save(MaintenancePreferences value)
    {
        value.Validate();
        using var lease = Lock(settings);
        if (revision == null || !ReadBytes(settings).AsSpan().SequenceEqual(revision))
            throw new InvalidOperationException(Translate("运维设置已变更，请重新打开窗口。", "Maintenance settings changed. Reopen the window."));
        revision = Write(settings, value);
    }

    /// <summary>从新到旧加载运维记录，不读取其他文件。</summary>
    /// <returns>脱敏汇总清单。</returns>
    internal MaintenanceSummary[] History()
    {
        byte[] bytes = ReadBytes(history);
        if (bytes.Length == 0)
            return [];
        var rows = JsonSerializer.Deserialize<MaintenanceSummary[]>(bytes, format);
        if (rows is not { Length: <= 100 } || rows.Any(row => row?.Tasks is not { Length: > 0 and <= 32 }
            || row.Tasks.Any(task => !Enum.IsDefined(task))))
            throw new InvalidDataException(Translate("运维历史损坏。", "Invalid maintenance history."));
        return rows;
    }

    /// <summary>同一独占锁内读取和追加记录，只保留最近 100 条。</summary>
    /// <param name="summary">不含原始输出和服务器配置的用户可读汇总。</param>
    internal void Append(MaintenanceSummary summary)
    {
        using var lease = Lock(history);
        Write(history, History().Prepend(summary).Take(100).ToArray());
    }

    /// <summary>防止异常大小或空文件覆盖现有设置。</summary>
    /// <param name="path">限定在 config 下的文件路径。</param>
    /// <returns>原始文件内容，不存在时返回空数组。</returns>
    static byte[] ReadBytes(string path)
    {
        if (!File.Exists(path))
            return [];
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        if (file.Length is <= 0 or > 1048576)
            throw new InvalidDataException(Translate("运维文件大小异常。", "Invalid maintenance file length."));
        var bytes = new byte[(int)file.Length];
        file.ReadExactly(bytes);
        return bytes;
    }

    /// <summary>为目标文件建立独占临时锁，独立实例不能交错写入。</summary>
    /// <param name="path">待写文件名。</param>
    /// <returns>随提交结束释放的文件句柄。</returns>
    static FileStream Lock(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        return new(path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);
    }

    /// <summary>写到同目录的唯一临时文件，完成后替换目标。</summary>
    /// <param name="path">目标文件。</param>
    /// <param name="value">已校验的偏好或记录。</param>
    /// <returns>新修订版的序列化内容。</returns>
    static byte[] Write(string path, object value)
    {
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(value, format);
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(temporary, bytes);
            File.Move(temporary, path, true);
            return bytes;
        }
        finally { File.Delete(temporary); }
    }
}
