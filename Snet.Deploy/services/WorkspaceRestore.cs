namespace Snet.Deploy;

/// <summary>工作台停止写入后，按已经验证的白名单执行恢复事务。未包含的文件原封不动。</summary>
internal static class WorkspaceRestore
{
    /// <summary>先写完全部临时文件，逐项原子替换并留存原件。任一写入失败或取消，按逆序还原本次修改。</summary>
    /// <param name="root">本机配置绝对路径。</param>
    /// <param name="entries">由完整性验证和格式检查提供的相对路径与文件内容。</param>
    /// <param name="token">在开始下一项写入或提交前可取消。</param>
    /// <returns>保留原配置的相对目录，没有覆盖时返回空。</returns>
    internal static string? Apply(string root, Dictionary<string, ReadOnlyMemory<byte>> entries, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        TransferStore.RejectLinks(Path.GetDirectoryName(root)!);
        Directory.CreateDirectory(root);
        TransferStore.RejectLinks(root);
        using var servers = Lock(root, "servers.json");
        using var maintenance = Lock(root, "maintenance.json");
        string id = Guid.NewGuid().ToString("N");
        string backups = $"before-restore-{DateTime.Now:yyyyMMdd-HHmmss}-{id[..8]}";
        var staged = new List<(string Temp, string Target, string? Backup)>(entries.Count);
        int committed = 0;
        try
        {
            foreach (var (name, content) in entries)
            {
                token.ThrowIfCancellationRequested();
                if (content.IsEmpty || content.Length > WorkspaceBackup.Limit(name))
                    throw new InvalidDataException(Translate("配置名称或长度无效。", "Invalid setting name or length."));
                string target = Path.Combine(root, name);
                string parent = Path.GetDirectoryName(target)!;
                Directory.CreateDirectory(parent);
                TransferStore.RejectLinks(parent);
                string? original = null;
                if (WorkspaceBackup.CheckPath(target))
                {
                    if (Directory.Exists(target))
                        throw new IOException(Translate("目标配置路径已被目录占用。", "A directory occupies a configuration file path."));
                    original = Path.Combine(root, backups, name);
                    Directory.CreateDirectory(Path.GetDirectoryName(original)!);
                    TransferStore.RejectLinks(Path.GetDirectoryName(original)!);
                }
                string temp = target + "." + id + ".tmp";
                using var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                staged.Add((temp, target, original));
                output.Write(content.Span);
                output.Flush(true);
            }
            foreach (var (temp, target, backup) in staged)
            {
                token.ThrowIfCancellationRequested();
                TransferStore.RejectLinks(temp);
                if (backup == null)
                    File.Move(temp, target);
                else
                {
                    TransferStore.RejectLinks(target);
                    File.Replace(temp, target, backup);
                }
                committed++;
            }
            return staged.Any(item => item.Backup != null) ? backups : null;
        }
        catch (Exception error)
        {
            List<Exception> failures = [];
            for (int i = committed - 1; i >= 0; i--)
            {
                var (_, target, backup) = staged[i];
                try
                {
                    if (backup == null)
                        File.Delete(target);
                    else
                        File.Move(backup, target, true);
                }
                catch (IOException ex) { failures.Add(ex); }
                catch (UnauthorizedAccessException ex) { failures.Add(ex); }
            }
            if (failures.Count > 0)
                throw new IOException(Translate("配置回退不完整，请检查原件目录：", "Rollback incomplete. Check original files in ") +
                    Path.Combine(root, backups), new AggregateException([error, .. failures]));
            throw;
        }
        finally
        {
            for (int i = committed; i < staged.Count; i++)
                File.Delete(staged[i].Temp);
        }
    }

    /// <summary>与正常服务器清单及批量运维设置使用同一把文件锁，避免与正在保存的实例交错。</summary>
    /// <param name="root">配置目录。</param>
    /// <param name="name">配置文件名。</param>
    /// <returns>临界区结束时自动释放的文件句柄。</returns>
    static FileStream Lock(string root, string name)
    {
        string path = Path.Combine(root, name + ".lock");
        WorkspaceBackup.CheckPath(path);
        return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);
    }
}
