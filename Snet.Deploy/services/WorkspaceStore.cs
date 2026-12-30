using System.Security.Cryptography;

namespace Snet.Deploy;

/// <summary>按本机文件隔离会话。仅持久化时独占锁，基于上次读取的内容拒绝过期写入。</summary>
/// <param name="destination">本机配置文件的完整路径。</param>
internal sealed class WorkspaceStore(string destination)
{
    string? revision;
    int writing;
    ServerGroupPath[] groups = [];

    /// <summary>在同一文件锁内加载配置与版本，避免迁移与另一实例的写入交错。</summary>
    /// <param name="legacy">首次启动时的旧配置路径。</param>
    /// <returns>已解密的本机工作区。</returns>
    public PortableWorkspace Load(string? legacy = null)
    {
        using var lease = Acquire();
        var data = Config.LoadOrMigrate(destination, legacy);
        groups = [.. data.Groups];
        revision = Revision();
        return data;
    }

    /// <summary>拒绝同一会话的并发快照，并在临界区检查其他进程的更改。</summary>
    /// <param name="servers">当前服务器列表。</param>
    /// <param name="packages">当前部署包清单。</param>
    /// <param name="token">提交原子替换前可取消。</param>
    /// <param name="directory">指定新分组目录，未指定时沿用已加载的目录。</param>
    /// <returns>凭据加密、配置备份与写入完成的任务。</returns>
    public async Task SaveAsync(IEnumerable<Target> servers, List<PackageProfile> packages, CancellationToken token, ServerGroupPath[]? directory = null)
    {
        if (Interlocked.Exchange(ref writing, 1) != 0)
            throw new InvalidOperationException(Translate("正在保存配置，请稍后重试。", "Configuration is being saved. Please retry."));
        try
        {
            token.ThrowIfCancellationRequested();
            var snapshot = servers.Select(server => server with { PackageIds = [.. server.PackageIds], Tags = [.. server.Tags] }).ToList();
            var catalog = packages.ToList();
            var nextGroups = directory?.ToArray() ?? groups;
            await Task.Run(() =>
            {
                using var lease = Acquire();
                if (revision == null || revision != Revision())
                    throw new InvalidOperationException(Translate("本机配置已更改，请重新打开程序后再保存。", "Configuration changed. Reopen the application before saving."));
                Config.SaveWorkspace(destination, snapshot, catalog, token, nextGroups);
                groups = nextGroups;
                revision = Revision();
            }, token).ConfigureAwait(false);
        }
        finally { Volatile.Write(ref writing, 0); }
    }

    /// <summary>使用同目录独占文件协调所有实例，正常退出与进程意外终止都会释放句柄。</summary>
    /// <returns>由调用方在读写结束时释放的文件锁。</returns>
    FileStream Acquire()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        try
        {
            return new FileStream(destination + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite,
                FileShare.None, 1, FileOptions.DeleteOnClose);
        }
        catch (IOException error)
        {
            throw new IOException(Translate("无法锁定配置文件，请检查目录或等待其他实例完成保存。", "Cannot lock configuration. Check the folder or wait for other instances."), error);
        }
    }

    /// <summary>比较实际文件内容，避免同一时间戳的不同配置被误认为是同一版本。</summary>
    /// <returns>文件内容摘要，空字符串表示首次启动。</returns>
    string Revision()
    {
        if (!File.Exists(destination))
            return "";
        using var stream = File.OpenRead(destination);
        return Convert.ToHexString(SHA256.HashData(stream));
    }
}
