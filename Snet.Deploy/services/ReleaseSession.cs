using System.Collections.Concurrent;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace Snet.Deploy;

/// <summary>对同轮发布的产物和操作凭证进行核对，终止或断线后仍可逐包确认结果。</summary>
internal sealed class ReleaseSession
{
    readonly ReleaseJournal journal;
    readonly Dictionary<(string Server, Guid Package), int> positions = [];
    readonly ConcurrentDictionary<(Guid Package, string Arch), string> artifacts = [];
    readonly ConcurrentDictionary<string, Lazy<Task<string>>> hashing = new(StringComparer.OrdinalIgnoreCase);
    readonly ConcurrentDictionary<string, IReadOnlyDictionary<string, string>> hashes = new(StringComparer.OrdinalIgnoreCase);
    readonly CancellationToken lifetime;

    /// <summary>本次发布的完整计划。</summary>
    internal ReleaseRun Plan { get; }

    /// <summary>创建逐包索引，恢复时锁定已使用的相同包和架构指纹。</summary>
    /// <param name="plan">已持久化的发布计划。</param>
    /// <param name="journal">任务存储。</param>
    /// <param name="token">共享构建和摘要计算的取消令牌。</param>
    internal ReleaseSession(ReleaseRun plan, ReleaseJournal journal, CancellationToken token)
    {
        Plan = plan;
        this.journal = journal;
        lifetime = token;
        for (int i = 0; i < plan.Tasks.Length; i++)
        {
            var step = plan.Tasks[i];
            positions.Add((step.Server, step.PackageId), i);
            if (step.Digest.Length != 0)
                VerifyArtifact(step.PackageId, step.Arch, step.Digest);
        }
    }

    /// <summary>选取创建发布单时的包顺序，新增加的关联不参加续跑。</summary>
    /// <param name="server">当前已预约的主机。</param>
    /// <param name="linked">已经校验过的主机关联包。</param>
    /// <returns>计划中尚未完成的部署包。</returns>
    internal PackageProfile[] Select(Target server, IReadOnlyList<PackageProfile> linked)
    {
        var key = ReleaseTask.Identity(server);
        var profiles = linked.ToDictionary(p => p.Id);
        return Plan.Tasks.Where(t => t.Server == key && t.Stage != ReleaseStep.Completed && profiles.ContainsKey(t.PackageId))
            .Select(t => profiles[t.PackageId]).ToArray();
    }

    /// <summary>返回当前包的持久化记录，配置变化时中止，禁止套用旧任务。</summary>
    /// <param name="target">已绑定的部署目标。</param>
    /// <returns>最近检查点。</returns>
    internal ReleaseTask Get(Target target) => Plan.Tasks[positions[(ReleaseTask.Identity(target), target.ActivePackageId)]];

    /// <summary>异步保存完成后再更新内存，写入失败时绝不先行启动安装。</summary>
    /// <param name="step">步骤的新状态。</param>
    /// <returns>检查点完成任务。</returns>
    internal async Task RecordAsync(ReleaseTask step)
    {
        int index = positions[(step.Server, step.PackageId)];
        await journal.SaveAsync(Plan.Id, index, step);
        Plan.Tasks[index] = step;
    }

    /// <summary>核验相同架构和包在同一轮中始终使用相同内容。</summary>
    /// <param name="package">共享包编号。</param>
    /// <param name="arch">已检测的目标架构。</param>
    /// <param name="digest">规范化内容指纹。</param>
    void VerifyArtifact(Guid package, string arch, string digest)
    {
        if (artifacts.GetOrAdd((package, arch), digest) != digest)
            throw new InvalidDataException(App.Translate("ReleaseArtifactChanged"));
    }

    /// <summary>对跨批次复用的 ZIP 只计算一次指纹，忽略项目重新打包产生的时间戳差异。</summary>
    /// <param name="target">已完成架构识别的服务器服务。</param>
    /// <param name="file">工作目录内已验证的 ZIP。</param>
    /// <param name="previous">远端原有的成功凭证。</param>
    /// <param name="token">单个主机的取消请求。</param>
    /// <returns>准备步骤的落盘任务。</returns>
    internal async Task PrepareAsync(Target target, string file, Guid previous, CancellationToken token)
    {
        var step = Get(target);
        var digest = await hashing.GetOrAdd(file, path => new(() => Task.Run(() => InspectAsync(path), lifetime)))
            .Value.WaitAsync(token);
        token.ThrowIfCancellationRequested();
        if (step.Arch != "" && step.Arch != target.Arch)
            throw new InvalidDataException(App.Translate("ReleaseArtifactChanged"));
        VerifyArtifact(step.PackageId, target.Arch, digest);
        await RecordAsync(step with { Stage = ReleaseStep.Prepared, Arch = target.Arch, Digest = digest, Previous = previous });
    }

    /// <summary>仅在当前批次工作目录内复用逐项指纹。全量上传不额外保留索引。</summary>
    /// <param name="file">共享构建缓存中的唯一 ZIP 路径。</param>
    /// <returns>已完成指纹核对的文件摘要，全量模式或未准备时为空。</returns>
    internal IReadOnlyDictionary<string, string>? FileHashes(string file) => hashes.GetValueOrDefault(file);

    /// <summary>单台服务器取消等待后共享计算可能仍在运行，缓存回收前统一等待并观察失败。</summary>
    /// <returns>所有已启动的指纹任务均已释放本地 ZIP 的任务。</returns>
    internal async Task DrainAsync()
    {
        var tasks = hashing.Values.Where(item => item.IsValueCreated).Select(item => (Task)item.Value);
        await Task.WhenAll(tasks).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
    }

    /// <summary>复用内容指纹计算中已读出的逐项摘要，成功后一次性发布只读索引。</summary>
    /// <param name="file">当前干净构建目录中的完整 ZIP。</param>
    /// <returns>发布单持久化的包级内容指纹。</returns>
    async Task<string> InspectAsync(string file)
    {
        var index = Plan.Mode == DeploymentMode.Full ? null : new Dictionary<string, string>(StringComparer.Ordinal);
        string digest = await FingerprintAsync(file, lifetime, index).ConfigureAwait(false);
        if (index != null)
            hashes[file] = index.AsReadOnly();
        return digest;
    }

    /// <summary>按条目名排序并对名称、权限位和内容分段哈希，不将整个文件载入内存。</summary>
    /// <param name="file">经过检查的部署包。</param>
    /// <param name="token">批次取消请求。</param>
    /// <param name="index">用于差异比较的可选条目摘要表，不参与包级指纹计算。</param>
    /// <returns>忽略 ZIP 时间戳和压缩级别的 SHA256。</returns>
    internal static async Task<string> FingerprintAsync(string file, CancellationToken token, Dictionary<string, string>? index = null)
    {
        using var zip = ZipFile.OpenRead(file);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var entry in zip.Entries.OrderBy(item => item.FullName, StringComparer.Ordinal))
        {
            token.ThrowIfCancellationRequested();
            hash.AppendData(SHA256.HashData(Encoding.UTF8.GetBytes(entry.FullName)));
            hash.AppendData(BitConverter.GetBytes(entry.ExternalAttributes));
            await using var source = await entry.OpenAsync(token);
            byte[] content = await SHA256.HashDataAsync(source, token);
            hash.AppendData(content);
            index?.Add(entry.FullName, Convert.ToHexString(content));
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }
}
