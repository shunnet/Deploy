using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Snet.Deploy;

/// <summary>使用独立用途的当前账户 DPAPI 保护整个配置快照。外层只有版本标识和密文，内部保留原始凭据绑定。</summary>
internal static class WorkspaceBackup
{
    const int MaximumFiles = 4096;
    const int MaximumBytes = 32 * 1024 * 1024;
    static readonly byte[] header = "Snet.Deploy.Backup/1\n"u8.ToArray();
    static readonly byte[] purpose = "Snet.Deploy.WorkspaceBackup.CurrentUser.v1"u8.ToArray();
    static readonly string[] settings =
        ["servers.json", "commands.json", "maintenance.json", "server-view.json", "workbench.json", "language.json", "skin.json"];
    static readonly JsonSerializerOptions format = new()
    {
        AllowDuplicateProperties = false, Converters = { new JsonStringEnumConverter() }
    };

    /// <summary>只枚举明确支持的设置，在目标目录写入临时密文，成功后一次性替换导出文件。</summary>
    /// <param name="root">程序配置目录。</param>
    /// <param name="file">用户选定的本机备份文件。</param>
    /// <param name="token">替换原备份前可随时取消。</param>
    /// <returns>备份完成的任务。</returns>
    internal static async Task ExportAsync(string root, string file, CancellationToken token)
    {
        await Task.CompletedTask.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
        token.ThrowIfCancellationRequested();
        root = TransferStore.LocalPath(root);
        file = TransferStore.LocalPath(file);
        if (file.Equals(root, StringComparison.OrdinalIgnoreCase) ||
            file.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException(Translate("请将备份保存到程序配置目录之外。", "Save the backup outside the configuration folder."));
        TransferStore.RejectLinks(Path.GetDirectoryName(file)!);
        CheckPath(file);
        TransferStore.RejectLinks(root);
        byte[] encrypted;
        using (var data = new MemoryStream())
        {
            try
            {
                using var writer = new BinaryWriter(data, Encoding.UTF8, true);
                int count = 0;
                foreach (var name in EnumerateSettings(root))
                {
                    token.ThrowIfCancellationRequested();
                    var path = Path.Combine(root, name);
                    TransferStore.RejectLinks(path);
                    using var source = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
                    if (++count > MaximumFiles || source.Length <= 0 || source.Length > Limit(name) ||
                        data.Length + name.Length + 5 + source.Length > MaximumBytes)
                        throw Invalid();
                    // 名称长度占一个字节，文件长度占四个字节。配置名均为白名单内的 ASCII 字符。
                    long start = data.Position;
                    writer.Write((byte)name.Length);
                    writer.Write(Encoding.ASCII.GetBytes(name));
                    writer.Write((int)source.Length);
                    var offset = (int)data.Position;
                    data.SetLength(offset + source.Length);
                    var content = data.GetBuffer().AsSpan(offset, (int)source.Length);
                    source.ReadExactly(content);
                    // 只备份设置时，不能用首次启动的空清单覆盖另一工作区。
                    if (Validate(name, content) is { Servers.Count: 0, Packages.Count: 0, Groups.Length: 0 })
                        data.SetLength(start);
                    data.Position = data.Length;
                }
                if (data.Length == 0)
                    throw new InvalidOperationException(Translate("没有可备份的配置。", "No configuration to back up."));
                token.ThrowIfCancellationRequested();
                encrypted = ProtectedData.Protect(data.GetBuffer().AsSpan(0, (int)data.Length), DataProtectionScope.CurrentUser, purpose);
            }
            finally { CryptographicOperations.ZeroMemory(data.GetBuffer()); }
        }

        string temp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                output.Write(header);
                output.Write(encrypted);
                output.Flush(true);
            }
            token.ThrowIfCancellationRequested();
            File.Move(temp, file, true);
        }
        finally { File.Delete(temp); }
    }

    /// <summary>在后台读取有界密文并检查全部配置，不加载、不迁移本机工作区，也不联系服务器。</summary>
    /// <param name="file">本机备份或应用启动前暂存的密文。</param>
    /// <param name="token">审核前的取消信号。</param>
    /// <returns>仅包含预览摘要及被审核密文的恢复计划。</returns>
    internal static async Task<WorkspaceBackupPlan> ReadAsync(string file, CancellationToken token)
    {
        await Task.CompletedTask.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
        token.ThrowIfCancellationRequested();
        file = TransferStore.LocalPath(file);
        TransferStore.RejectLinks(file);
        await using var input = File.Open(file, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (input.Length <= header.Length || input.Length > MaximumBytes + 65536)
            throw Invalid();
        var bytes = new byte[(int)input.Length];
        await input.ReadExactlyAsync(bytes, token).ConfigureAwait(false);
        return Decode(bytes, token, (entries, workspace) =>
            new WorkspaceBackupPlan(bytes, [.. entries.Keys], workspace?.Servers.Count ?? 0, workspace?.Packages.Count ?? 0));
    }

    /// <summary>只提交用户确认的密文快照，原文件可从独立回退目录恢复。</summary>
    /// <param name="root">程序配置目录。</param>
    /// <param name="plan">已经用户确认的恢复计划。</param>
    /// <param name="token">提交前和文件替换期间的取消信号。</param>
    /// <returns>被替换原件的配置相对目录，如无被替换文件则为空。</returns>
    internal static async Task<string?> RestoreAsync(string root, WorkspaceBackupPlan plan, CancellationToken token)
    {
        await Task.CompletedTask.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
        return Decode(plan.EncryptedBytes.Span, token, (entries, _) =>
            WorkspaceRestore.Apply(TransferStore.LocalPath(root), entries, token));
    }

    /// <summary>按长度界定每个条目，严格验证文件名、重复路径和 JSON 结构，使用结束立即擦除明文。</summary>
    /// <typeparam name="T">审核摘要或恢复结果。</typeparam>
    /// <param name="archive">待核验的完整备份。</param>
    /// <param name="token">解密或解析过程中的取消信号。</param>
    /// <param name="use">仅在所有条目均校验通过后读取快照。</param>
    /// <returns>审核或提交的结果。</returns>
    static T Decode<T>(ReadOnlySpan<byte> archive, CancellationToken token,
        Func<Dictionary<string, ReadOnlyMemory<byte>>, PortableWorkspace?, T> use)
    {
        token.ThrowIfCancellationRequested();
        if (!archive.StartsWith(header))
            throw Invalid();
        byte[] plain;
        try { plain = ProtectedData.Unprotect(archive[header.Length..], DataProtectionScope.CurrentUser, purpose); }
        catch (CryptographicException error)
        {
            throw new InvalidDataException(Translate("备份损坏或不属于当前 Windows 账户。", "Backup is damaged or belongs to another Windows account."), error);
        }
        try
        {
            if (plain.Length is <= 0 or > MaximumBytes)
                throw Invalid();
            using var reader = new BinaryReader(new MemoryStream(plain, false));
            var entries = new Dictionary<string, ReadOnlyMemory<byte>>(StringComparer.OrdinalIgnoreCase);
            PortableWorkspace? workspace = null;
            while (reader.BaseStream.Position < plain.Length)
            {
                token.ThrowIfCancellationRequested();
                byte size = reader.ReadByte();
                if (size is 0 or > 75 || reader.BaseStream.Position + size + 4 > plain.Length || entries.Count >= MaximumFiles)
                    throw Invalid();
                string name = Encoding.ASCII.GetString(reader.ReadBytes(size));
                int length = reader.ReadInt32();
                if (length <= 0 || length > Limit(name) || reader.BaseStream.Position + length > plain.Length)
                    throw Invalid();
                var bytes = plain.AsMemory((int)reader.BaseStream.Position, length);
                if (!entries.TryAdd(name, bytes))
                    throw Invalid();
                workspace = Validate(name, bytes.Span) ?? workspace;
                if (workspace is { Servers.Count: 0, Packages.Count: 0, Groups.Length: 0 })
                    throw Invalid();
                reader.BaseStream.Position += length;
            }
            token.ThrowIfCancellationRequested();
            return use(entries, workspace);
        }
        finally { CryptographicOperations.ZeroMemory(plain); }
    }

    /// <summary>跳过审计、网络回执、断点、密钥文件和所有临时文件，目录偏好只允许本层主机摘要。</summary>
    /// <param name="root">已验证的配置目录。</param>
    /// <returns>可备份的相对名称。</returns>
    static IEnumerable<string> EnumerateSettings(string root)
    {
        foreach (var name in settings)
            if (CheckPath(Path.Combine(root, name)))
                yield return name;
        string files = Path.Combine(root, "files");
        if (!CheckPath(files))
            yield break;
        foreach (var path in Directory.EnumerateFiles(files, "*.json"))
        {
            string name = "files/" + Path.GetFileName(path);
            if (Limit(name) > 0)
                yield return name;
        }
    }

    /// <summary>拒绝符号链接及目录联接，包括指向不存在文件的链接。</summary>
    /// <param name="path">父目录已校验的文件名。</param>
    /// <returns>条目存在时为真。</returns>
    internal static bool CheckPath(string path)
    {
        try
        {
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw Invalid();
            return true;
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException) { return false; }
    }

    /// <summary>只允许受支持的相对文件名，不接受目录跳转、盘符、设备名与备用数据流。</summary>
    /// <param name="name">候选相对路径。</param>
    /// <returns>最大字节数，名单之外为零。</returns>
    internal static int Limit(string name) => name switch
    {
        "servers.json" => 16 * 1024 * 1024,
        "server-view.json" => 8 * 1024 * 1024,
        "commands.json" => 4 * 1024 * 1024,
        "workbench.json" => WorkbenchPreferences.MaximumBytes,
        "maintenance.json" => 1024 * 1024,
        "language.json" or "skin.json" => 4096,
        _ => name.Length == 75 && name.StartsWith("files/", StringComparison.Ordinal) && name.EndsWith(".json", StringComparison.Ordinal)
             && name.AsSpan(6, 64).IndexOfAnyExcept("0123456789abcdefABCDEF") < 0 ? 4 * 1024 * 1024 : 0
    };

    /// <summary>按应用读取规则验证配置，保留原字节以免改写内层凭据、主机标识和方案引用。</summary>
    /// <param name="name">已在白名单中的相对路径。</param>
    /// <param name="bytes">对应的原始配置。</param>
    /// <returns>服务器清单对应的工作区，其余条目返回空。</returns>
    static PortableWorkspace? Validate(string name, ReadOnlySpan<byte> bytes)
    {
        if (bytes.StartsWith(Encoding.UTF8.Preamble))
            bytes = bytes[Encoding.UTF8.Preamble.Length..];
        switch (name)
        {
            case "servers.json":
                return Config.DeserializeWorkspace(Encoding.UTF8.GetString(bytes));
            case "commands.json":
                (JsonSerializer.Deserialize<QuickCommandStore>(bytes, format) ?? throw Invalid()).Validate();
                break;
            case "maintenance.json":
                (JsonSerializer.Deserialize<MaintenancePreferences>(bytes, format) ?? throw Invalid()).Validate();
                break;
            case "workbench.json":
                (JsonSerializer.Deserialize<WorkbenchPreferences>(bytes, format) ?? throw Invalid()).Validate();
                break;
            case "server-view.json":
                var view = JsonSerializer.Deserialize<ServerViewPreferences>(bytes, format);
                if (view?.Collapsed is not { Length: <= 30000 } ||
                    view.Collapsed.Any(group => group?.Path == null || string.IsNullOrWhiteSpace(group.Project)))
                    throw Invalid();
                break;
            case "language.json" or "skin.json":
                var data = JsonSerializer.Deserialize<Dictionary<string, string>>(bytes, format) ?? throw Invalid();
                if (name == "language.json" ? data.GetValueOrDefault("LanguageType") is not ("zh" or "en")
                    : data.GetValueOrDefault("SkinType") is not ("Light" or "Dark"))
                    throw Invalid();
                break;
            default:
                if (JsonSerializer.Deserialize<DirectoryHistory>(bytes, format) is not { Stars: not null, Recent: not null })
                    throw Invalid();
                break;
        }
        return null;
    }

    /// <summary>避免将配置值回显到日志。</summary>
    /// <returns>适合界面直接显示的异常。</returns>
    static InvalidDataException Invalid() => new(Translate("备份格式、配置路径或大小无效。最多 4096 个文件、总计 32 MiB。",
        "Invalid backup format, path or size. Limit 4096 files and 32 MiB in total."));
}
