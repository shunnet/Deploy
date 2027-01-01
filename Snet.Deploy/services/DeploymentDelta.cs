using System.Buffers;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;

namespace Snet.Deploy;

/// <summary>逐文件比较发布包，并生成仅含变化数据和还原清单的临时增量包。</summary>
internal static class DeploymentDelta
{
    /// <summary>限制清单体积，文件正文独立流式处理，沿用完整包的 4 GiB 单文件与 8 GiB 总量限制。</summary>
    const int MaximumManifest = 32 * 1024 * 1024;

    /// <summary>比较已校验包与当前版本。仅请求远端对同路径、同长度文件及需保留的生产配置计算摘要。</summary>
    /// <param name="zip">本次构建或导入的完整 ZIP。</param>
    /// <param name="target">已绑定的单包发布设置。</param>
    /// <param name="inspect">经已固定指纹的 SSH 通道传递路径和长度，返回当前版本清单。</param>
    /// <param name="token">中断本地读取及远端检查的令牌。</param>
    /// <param name="hashes">当前构建缓存对应的已验证摘要，独立比较时逐个计算。</param>
    /// <returns>文件状态、传输估算以及仅当前上传可使用的复用依据。</returns>
    internal static async Task<DeploymentDiff> CompareAsync(string zip, Target target,
        Func<byte[], CancellationToken, Task<string>> inspect, CancellationToken token, IReadOnlyDictionary<string, string>? hashes = null)
    {
        if (SynchronizationContext.Current != null)
            await Task.CompletedTask.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
        token.ThrowIfCancellationRequested();
        using var archive = ZipFile.OpenRead(zip);
        Package.Check(zip, target.Entry, target.Net, token);
        if (archive.Entries.Count > 100000)
            throw new InvalidDataException(App.Translate("DeltaInvalid"));
        var sizes = archive.Entries.ToDictionary(item => item.FullName, item => item.Length, StringComparer.Ordinal);
        if (hashes != null && (hashes.Count != sizes.Count || sizes.Keys.Any(path => !hashes.ContainsKey(path))))
            throw new InvalidDataException(App.Translate("ReleaseArtifactChanged"));
        byte[] request = JsonSerializer.SerializeToUtf8Bytes(sizes);
        if (request.Length > MaximumManifest)
            throw new InvalidDataException(App.Translate("DeltaInvalid"));
        var response = await inspect(request, token).ConfigureAwait(false);
        Dictionary<string, (long Bytes, string Hash)> remote;
        try { remote = ReadInventory(response, token); }
        catch (Exception error) when (error is JsonException or InvalidOperationException)
        {
            throw new InvalidDataException(App.Translate("DeltaInvalid"), error);
        }
        var files = new List<DeploymentDiffFile>(Math.Max(sizes.Count, remote.Count));
        long full = new FileInfo(zip).Length, reused = 0;
        foreach (var item in archive.Entries)
        {
            token.ThrowIfCancellationRequested();
            string name = item.FullName;
            if (name.EndsWith('/'))
                continue;
            if (!remote.Remove(name, out var existing))
            {
                files.Add(new(name, DeploymentDiffKind.Added, item.Length));
                continue;
            }
            bool preserve = target.PreserveProduction && name == "appsettings.Production.json";
            bool same = existing.Bytes == item.Length;
            if ((same || preserve) && existing.Hash.Length != 64)
                throw new InvalidDataException(App.Translate("DeltaInvalid"));
            if (preserve || same && (hashes?[name] ?? await HashAsync(item, null, token).ConfigureAwait(false)) == existing.Hash)
            {
                files.Add(new(name, preserve ? DeploymentDiffKind.Preserved : DeploymentDiffKind.Unchanged,
                    existing.Bytes) { ReuseHash = existing.Hash });
                reused += item.CompressedLength;
            }
            else
                files.Add(new(name, DeploymentDiffKind.Changed, item.Length));
        }
        foreach (var (name, existing) in remote)
        {
            token.ThrowIfCancellationRequested();
            files.Add(new(name, IsDependency(name) ? DeploymentDiffKind.Obsolete : DeploymentDiffKind.Preserved, existing.Bytes));
        }
        // 预览不重新压缩整个包。自动模式在真正上传前还会核对增量包的实际长度。
        long estimate = Math.Min(full, full - reused + archive.Entries.Count * 64L + 128);
        return new(files, full, estimate);
    }

    /// <summary>解析服务端的普通文件清单。无法核实的响应不得当作首次发布。</summary>
    /// <param name="response">每一项依次包含路径、字节数和可选内容摘要的 JSON 数组。</param>
    /// <param name="token">取消大清单的逐条检查。</param>
    /// <returns>区分大小写且无重复路径的文件索引。</returns>
    static Dictionary<string, (long Bytes, string Hash)> ReadInventory(string response, CancellationToken token)
    {
        var result = new Dictionary<string, (long, string)>(StringComparer.Ordinal);
        using var document = JsonDocument.Parse(response);
        foreach (var row in document.RootElement.EnumerateArray())
        {
            token.ThrowIfCancellationRequested();
            if (row.GetArrayLength() != 3 || row[0].GetString() is not { Length: > 0 } name ||
                !row[1].TryGetInt64(out long length) || length < 0 || row[2].GetString() is not { } hash ||
                hash.Length != 0 && (hash.Length != 64 || !hash.All(char.IsAsciiHexDigit)) ||
                !result.TryAdd(name, (length, hash)))
                throw new InvalidDataException(App.Translate("DeltaInvalid"));
        }
        return result;
    }

    /// <summary>仅按文件名提示可能遗留的 .NET 或本机依赖，不参与删除或覆盖决策。</summary>
    /// <param name="path">仅存在于服务器的相对路径。</param>
    /// <returns>属于可能的旧依赖时返回真。</returns>
    static bool IsDependency(string path)
    {
        string name = path[(path.LastIndexOf('/') + 1)..];
        return name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".pdb", StringComparison.OrdinalIgnoreCase)
            || name.EndsWith(".so", StringComparison.OrdinalIgnoreCase) || name.Contains(".so.", StringComparison.OrdinalIgnoreCase)
            || name.EndsWith(".deps.json", StringComparison.OrdinalIgnoreCase)
            || name.EndsWith(".runtimeconfig.json", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>保留全部目录项和文件顺序，变化内容使用序号存储，避免与包内文件名冲突。</summary>
    /// <param name="zip">已比较且在上传期间保持只读的完整包。</param>
    /// <param name="diff">本次比较产生的复用依据。</param>
    /// <param name="destination">由本次上传独占的可写临时流。</param>
    /// <param name="token">取消大文件的读取及压缩。</param>
    /// <param name="hashes">当前构建的可选逐文件摘要，实际写入增量包时再次核对。</param>
    /// <returns>通过独立 SSH 命令交付的清单 SHA-256。</returns>
    internal static async Task<string> PackAsync(string zip, DeploymentDiff diff, Stream destination, CancellationToken token,
        IReadOnlyDictionary<string, string>? hashes = null)
    {
        if (SynchronizationContext.Current != null)
            await Task.CompletedTask.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
        token.ThrowIfCancellationRequested();
        using var source = ZipFile.OpenRead(zip);
        await using var delta = new ZipArchive(destination, ZipArchiveMode.Create, true);
        var files = diff.Files.ToDictionary(file => file.Path, StringComparer.Ordinal);
        var manifest = new List<DeploymentDeltaEntry>(source.Entries.Count);
        foreach (var item in source.Entries)
        {
            token.ThrowIfCancellationRequested();
            string name = item.FullName;
            if (name.EndsWith('/'))
            {
                manifest.Add(new(name, 0, "", false));
                continue;
            }
            var file = files[name];
            if (file.ReuseHash != null)
                manifest.Add(new(name, file.Bytes, file.ReuseHash, true));
            else
            {
                await using var payload = delta.CreateEntry($"data/{manifest.Count}", CompressionLevel.Fastest).Open();
                string digest = await HashAsync(item, payload, token).ConfigureAwait(false);
                if (hashes != null && hashes[name] != digest)
                    throw new InvalidDataException(App.Translate("ReleaseArtifactChanged"));
                manifest.Add(new(name, item.Length, digest, false));
            }
        }
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(manifest);
        if (bytes.Length > MaximumManifest)
            throw new InvalidDataException(App.Translate("DeltaInvalid"));
        await using var index = delta.CreateEntry("manifest.json", CompressionLevel.Fastest).Open();
        await index.WriteAsync(bytes, token).ConfigureAwait(false);
        return Convert.ToHexString(SHA256.HashData(bytes));
    }

    /// <summary>以固定大小的缓冲区计算文件摘要，新增和变化文件在同一遍读取中写入增量包。</summary>
    /// <param name="item">完整包中的一个普通文件。</param>
    /// <param name="destination">增量数据流，纯比较时为空。</param>
    /// <param name="token">中断解压、摘要计算和写入的令牌。</param>
    /// <returns>文件未压缩内容的 SHA-256。</returns>
    static async Task<string> HashAsync(ZipArchiveEntry item, Stream? destination, CancellationToken token)
    {
        await using var source = item.Open();
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = ArrayPool<byte>.Shared.Rent((int)Math.Clamp(item.Length, 1, 128 * 1024));
        try
        {
            long remaining = item.Length;
            int count;
            while ((count = await source.ReadAsync(buffer, token).ConfigureAwait(false)) != 0)
            {
                remaining -= count;
                if (remaining < 0)
                    throw new InvalidDataException(App.Translate("DeltaInvalid"));
                hash.AppendData(buffer, 0, count);
                if (destination != null)
                    await destination.WriteAsync(buffer.AsMemory(0, count), token).ConfigureAwait(false);
            }
            if (remaining != 0)
                throw new InvalidDataException(App.Translate("DeltaInvalid"));
            return Convert.ToHexString(hash.GetHashAndReset());
        }
        finally { ArrayPool<byte>.Shared.Return(buffer, clearArray: true); }
    }
}
