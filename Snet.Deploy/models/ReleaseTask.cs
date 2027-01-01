using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Snet.Deploy;

/// <summary>发布单中的一个主机和包；只记录绑定摘要、显示信息和执行状态。</summary>
/// <param name="Server">主机稳定标识。</param>
/// <param name="PackageId">原包标识。</param>
/// <param name="Endpoint">服务器名称和 SSH 地址。</param>
/// <param name="Package">包名及生效服务名。</param>
/// <param name="Settings">生效配置和主机指纹的摘要。</param>
internal sealed record ReleaseTask(string Server, Guid PackageId, string Endpoint, string Package, string Settings)
{
    /// <summary>每次写入服务前生成的新事务编号，和远端凭证一一对应。</summary>
    public Guid Operation { get; init; }

    /// <summary>最近一次发布阶段。</summary>
    public ReleaseStep Stage { get; init; }

    /// <summary>本轮已准备的程序内容指纹。</summary>
    public string Digest { get; init; } = "";

    /// <summary>实际发布的二进制架构。</summary>
    public string Arch { get; init; } = "";

    /// <summary>写入之前的服务凭证，用于拒绝覆盖其他新发布。</summary>
    public Guid Previous { get; init; }

    /// <summary>用于工作台核对的本地化阶段。</summary>
    [JsonIgnore]
    public string Status => Stage switch
    {
        ReleaseStep.Queued => App.Translate("TaskQueued"),
        ReleaseStep.Prepared => App.Translate("TaskPrepared"),
        ReleaseStep.Applying => App.Translate("TaskUnconfirmed"),
        ReleaseStep.Failed => App.Translate("TaskBlocked"),
        ReleaseStep.Completed => App.Translate("TaskDone"),
        _ => throw new InvalidDataException()
    };

    /// <summary>同一地址允许多个不同服务的服务器记录，按主机、用户和关联包区分。</summary>
    /// <param name="host">原始服务器。</param>
    /// <returns>不含密码和私钥的主机标识。</returns>
    internal static string Identity(Target host) => $"{host.User}@{host.Host.ToLowerInvariant()}:{host.Port}\n{host.Project}\n{host.Name}";

    /// <summary>冻结有效设置的摘要，不把环境变量或命令参数存入任务文件。</summary>
    /// <param name="host">已选主机。</param>
    /// <param name="profile">待部署的关联包。</param>
    /// <returns>只包含恢复所需标识的新任务。</returns>
    internal static ReleaseTask Create(Target host, PackageProfile profile)
    {
        var settings = PackageProfile.From(profile.EffectiveSettings(host), "", profile.Id);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new { host.Pin, settings });
        try
        {
            return new(Identity(host), profile.Id, $"{host.Name} · {host.Host}:{host.Port}",
                $"{profile.Name} · {settings.Settings.Unit}", Convert.ToHexString(SHA256.HashData(bytes)));
        }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }
}
