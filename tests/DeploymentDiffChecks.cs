using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using Snet.Deploy;

/// <summary>在隔离目录检查真实 ZIP 内容比较、增量包结构和取消路径，不连接服务器。</summary>
internal static class DeploymentDiffChecks
{
    /// <summary>验证同长度不同内容、生产配置覆盖开关、空目录与旧依赖继承。</summary>
    /// <returns>完成所有本地差异检查与临时目录回收的任务。</returns>
    internal static async Task RunAsync()
    {
        var root = Directory.CreateTempSubdirectory("snet-delta-test-");
        try
        {
            var target = new Target { Name = "Fixture", Project = "Tests", Host = "localhost", Source = "test.zip", Entry = "Demo.dll", Net = 11 };
            string zip = Path.Combine(root.FullName, "package.zip");
            var binary = new byte[512 * 1024];
            new Random(379).NextBytes(binary);
            using (var package = ZipFile.Open(zip, ZipArchiveMode.Create))
            {
                void Add(string path, byte[] bytes)
                {
                    using var file = package.CreateEntry(path).Open();
                    file.Write(bytes);
                }
                Add("Demo.dll", binary);
                Add("Demo.runtimeconfig.json", """{"runtimeOptions":{"tfm":"net11.0"}}"""u8.ToArray());
                Add("settings/新建.txt", "v1"u8.ToArray());
                Add("same-size.bin", "new"u8.ToArray());
                Add("appsettings.Production.json", "package"u8.ToArray());
                package.CreateEntry("empty/");
            }
            string digest = Convert.ToHexString(SHA256.HashData(binary));
            string configHash = Convert.ToHexString(SHA256.HashData("site"u8));
            string previousHash = Convert.ToHexString(SHA256.HashData("old"u8));
            Task<string> Inspect(byte[] request, CancellationToken token)
            {
                token.ThrowIfCancellationRequested();
                var sizes = JsonSerializer.Deserialize<Dictionary<string, long>>(request)!;
                if (sizes["Demo.dll"] != binary.Length || sizes["empty/"] != 0 || sizes.Count != 6)
                    throw new InvalidOperationException("Unexpected comparison request");
                object[][] rows =
                [
                    ["Demo.dll", binary.Length, digest], ["same-size.bin", 3, previousHash],
                    ["appsettings.Production.json", 4, configHash], ["site.db", 20L << 30, ""], ["lib/old.dll", 12, ""]
                ];
                return Task.FromResult(JsonSerializer.Serialize(rows));
            }
            var diff = await DeploymentDelta.CompareAsync(zip, target, Inspect, CancellationToken.None);
            if (diff is not { Unchanged: 1, Preserved: 2, Changed: 1, Added: 2, Obsolete: 1 } ||
                diff.SavedBytes < 450000 || diff.FullBytes != new FileInfo(zip).Length ||
                diff.Files.Single(item => item.Path == "same-size.bin").Kind != DeploymentDiffKind.Changed)
                throw new InvalidOperationException("Invalid deployment comparison");
            var hashes = new Dictionary<string, string>(StringComparer.Ordinal);
            string fingerprint = await ReleaseSession.FingerprintAsync(zip, CancellationToken.None, hashes);
            var cached = await DeploymentDelta.CompareAsync(zip, target, Inspect, CancellationToken.None, hashes);
            if (hashes.Count != 6 || hashes["Demo.dll"] != digest || !cached.Files.SequenceEqual(diff.Files) ||
                fingerprint != await ReleaseSession.FingerprintAsync(zip, CancellationToken.None))
                throw new InvalidOperationException("Cached content hashes differ from uncached comparison");
            using var stream = new MemoryStream();
            string expected = await DeploymentDelta.PackAsync(zip, cached, stream, CancellationToken.None, hashes);
            using (var delta = new ZipArchive(stream, ZipArchiveMode.Read, true))
            {
                if (stream.Length > 4096 || !delta.Entries.Select(item => item.FullName)
                    .SequenceEqual(["data/1", "data/2", "data/3", "manifest.json"]))
                    throw new InvalidOperationException("Unchanged or preserved file was transmitted");
                using var index = delta.GetEntry("manifest.json")!.Open();
                using var buffer = new MemoryStream();
                await index.CopyToAsync(buffer);
                byte[] bytes = buffer.ToArray();
                var manifest = JsonSerializer.Deserialize<DeploymentDeltaEntry[]>(bytes)!;
                if (expected != Convert.ToHexString(SHA256.HashData(bytes)) || manifest.Length != 6 ||
                    !manifest[0].Reuse || manifest[0].Hash != digest || !manifest[4].Reuse ||
                    manifest[4].Hash != configHash || manifest[4].Bytes != 4 || manifest[5].Path != "empty/" ||
                    manifest[3].Hash != Convert.ToHexString(SHA256.HashData("new"u8)))
                    throw new InvalidOperationException("Incorrect incremental manifest");
            }
            try
            {
                hashes["same-size.bin"] = previousHash;
                using var mismatched = new MemoryStream();
                await DeploymentDelta.PackAsync(zip, cached, mismatched, CancellationToken.None, hashes);
                throw new InvalidOperationException("Changed payload accepted despite mismatched fingerprint");
            }
            catch (InvalidDataException) { }
            var overwrite = await DeploymentDelta.CompareAsync(zip, target with { PreserveProduction = false },
                Inspect, CancellationToken.None);
            if (overwrite is not { Changed: 2, Preserved: 1 } || overwrite.Files
                .Single(item => item.Path == "appsettings.Production.json").ReuseHash != null)
                throw new InvalidOperationException("Production overwrite mode ignored");
            var first = await DeploymentDelta.CompareAsync(zip, target, (_, _) => Task.FromResult("[]"), CancellationToken.None);
            if (first is not { Added: 5, Unchanged: 0, SavedBytes: 0 })
                throw new InvalidOperationException("Unexpected first deployment comparison");
            try
            {
                await DeploymentDelta.CompareAsync(zip, target, Inspect, new CancellationToken(true));
                throw new InvalidOperationException("Comparison ignored cancellation");
            }
            catch (OperationCanceledException) { }
            try
            {
                await DeploymentDelta.CompareAsync(zip, target, (_, _) => Task.FromResult("""[["Demo.dll",524288,""]]"""),
                    CancellationToken.None);
                throw new InvalidOperationException("Missing digest accepted");
            }
            catch (InvalidDataException) { }
            await using var remote = new Remote(target);
            try
            {
                await remote.UploadAsync(zip, _ => { }, CancellationToken.None, null, "bad-id", DeploymentMode.Incremental);
                throw new InvalidOperationException("Invalid deployment identifier accepted");
            }
            catch (InvalidDataException) { }
            var step = new ReleaseTask(ReleaseTask.Identity(target), target.ActivePackageId, "local", "fixture", "settings");
            var plan = new ReleaseRun(Guid.NewGuid(), DateTimeOffset.UtcNow, DeploymentMode.Auto, [step]);
            var session = new ReleaseSession(plan, new ReleaseJournal(root.FullName), CancellationToken.None);
            string cachedZip;
            await using (var cache = new BuildCache(CancellationToken.None, session))
            {
                cachedZip = await cache.GetPackageAsync(target with { Source = zip });
                try
                {
                    await session.PrepareAsync(target, cachedZip, Guid.Empty, new CancellationToken(true));
                    throw new InvalidOperationException("Cancelled wait was not interrupted");
                }
                catch (OperationCanceledException) { }
            }
            if (session.FileHashes(cachedZip)?["Demo.dll"] != digest || Directory.Exists(Path.GetDirectoryName(cachedZip)))
                throw new InvalidOperationException("Deferred fingerprint reader did not drain before cleanup");
            Console.WriteLine("OK release comparison, production settings, shared hashing, incremental payload and cancellation");
        }
        finally { root.Delete(true); }
    }
}
