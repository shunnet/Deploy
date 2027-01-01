using System.Text.RegularExpressions;

namespace Snet.Deploy;

/// <summary>仅处理用户确认的临时挂载。清单只提供候选项，提权后再次按内核设备和文件系统身份核对。</summary>
internal static class VolumeMount
{
    /// <summary>限定为有明确只读日志恢复策略的本地文件系统。</summary>
    /// <param name="fileSystem">lsblk 报告的文件系统类型。</param>
    /// <returns>本工具能以受限选项挂载的类型。</returns>
    public static bool SupportsFileSystem(string fileSystem) => fileSystem is "ext4" or "xfs";

    /// <summary>仅接受标准分区设备名、规范的 UUID、设备号和正容量，拒绝设备链接、整盘及任意脚本字符。</summary>
    /// <param name="volume">来自最近一次磁盘清单的卷。</param>
    /// <returns>标识完整且适合核对时返回真。</returns>
    public static bool HasValidIdentity(DiskVolume volume) =>
        volume is { Size: > 0, Name.Length: > 0 and <= 32, DeviceId.Length: > 0 and <= 16, Uuid.Length: 36 } &&
        SupportsFileSystem(volume.FileSystem) && volume.Path == "/dev/" + volume.Name &&
        Regex.IsMatch(volume.Name, @"\A(?:(?:sd|vd|xvd)[a-z]+|nvme[0-9]+n[0-9]+p|mmcblk[0-9]+p)[1-9][0-9]*\z") &&
        Regex.IsMatch(volume.DeviceId, @"\A[1-9][0-9]*:[0-9]+\z") &&
        Guid.TryParseExact(volume.Uuid, "D", out var uuid) && uuid != Guid.Empty &&
        uuid.ToString("D").Equals(volume.Uuid, StringComparison.OrdinalIgnoreCase);

    /// <summary>只有清单排除了系统盘、占用和已挂载状态，且身份完整时才允许出现确认入口。</summary>
    /// <param name="volume">当前选中的分区。</param>
    /// <returns>是否可以发起临时挂载确认。</returns>
    public static bool CanMount(DiskVolume volume) =>
        volume is { CanMount: true, MountPoint: "" } && HasValidIdentity(volume);

    /// <summary>以文件系统 UUID 派生固定目录，不接受自由输入的挂载路径。</summary>
    /// <param name="volume">等待确认的分区。</param>
    /// <returns>用户确认框和远端操作共用的绝对路径。</returns>
    public static string MountPoint(DiskVolume volume) => HasValidIdentity(volume)
        ? "/mnt/snet-" + volume.Uuid.ToLowerInvariant()
        : throw new InvalidDataException(App.Translate("InvalidPartitionIdentityRefreshDisks"));

    /// <summary>向脚本传递严格校验的设备标识与读写模式，sudo 凭据仅通过 SSH 标准输入发送。</summary>
    /// <param name="session">此次挂载专用的命令通道。</param>
    /// <param name="volume">用户核对过的分区快照。</param>
    /// <param name="writable">仅在额外确认读写后为真。</param>
    /// <returns>仅能临时挂载指定分区的远程命令。</returns>
    internal static string Command(Remote session, DiskVolume volume, bool writable)
    {
        if (!CanMount(volume) || writable && volume.ReadOnly)
            throw new InvalidOperationException(App.Translate("MountModeNotAvailablePartitionRefresh"));
        string arguments = FormattableString.Invariant(
            $"set -- '{volume.Name}' '{volume.DeviceId}' '{volume.Uuid.ToLowerInvariant()}' '{volume.FileSystem}' '{volume.Size}' '{(writable ? "rw" : "ro")}'\n");
        return Remote.Script("volume-mount", session.AdminPrefix(true) + arguments);
    }

    /// <summary>确认后建立独立 SSH 通道执行一次临时挂载，不复用传输连接、不自动重试。</summary>
    /// <param name="target">已核验指纹和连接状态的服务器。</param>
    /// <param name="volume">确认框中展示的原分区。</param>
    /// <param name="writable">用户是否明确申请读写模式。</param>
    /// <param name="token">用户取消或服务器发生切换时的令牌。</param>
    /// <returns>已在服务器核对设备号和挂载选项的目标目录。</returns>
    public static async Task<string> MountAsync(Target target, DiskVolume volume, bool writable, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var snapshot = target with { };
        snapshot.RequireVerifiedConnection();
        await using var session = new Remote(snapshot);
        string command = Command(session, volume, writable);
        string result;
        try
        {
            result = await session.RunAsync(command, token, 45, admin: true).ConfigureAwait(false);
        }
        catch (Exception ex) when (!token.IsCancellationRequested)
        {
            throw new IOException(App.Translate("MountResultUnknownRefreshDisksCheck") + " " + ex.Message, ex);
        }
        CheckResult(result);
        return MountPoint(volume);
    }

    /// <summary>仅将远端复核成功的明确标记视为完成，断线或未知结果需先刷新清单。</summary>
    /// <param name="result">挂载脚本返回的状态码。</param>
    internal static void CheckResult(string result)
    {
        if (result == "SNET_MOUNTED")
            return;
        throw new IOException(result switch
        {
            "SNET_CHANGED" => App.Translate("DeviceIdentityChangedOrUUIDDuplicated"),
            "SNET_BUSY" => App.Translate("DiskUseReadOnlyOrBeing"),
            "SNET_DIRECTORY" => App.Translate("MountStoppedDirectoryNotEmptyUntrusted"),
            "SNET_FAILED" => App.Translate("MountFailedCheckFileSystemKernel"),
            _ => App.Translate("MountResultUnknownRefreshDisksFirst")
        });
    }
}
