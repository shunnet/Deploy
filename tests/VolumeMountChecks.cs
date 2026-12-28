using System.Text;
using Snet.Deploy;

/// <summary>离线核对挂载授权、设备标识、脚本传参和回执。不会连接服务器或实际挂载。</summary>
internal static class VolumeMountChecks
{
    /// <summary>验证可挂载分区及过期、未授权、只读或输入异常的请求。</summary>
    public static void Run()
    {
        var target = new Target { Host = "preview.invalid", User = "deploy", Approved = true, Pin = "test",
            SshVerified = true, UserService = true, SudoPassword = "offline-sample-not-in-command" };
        using var session = new Remote(target);
        var part = new DiskVolume { Name = "sdb1", Path = "/dev/sdb1", Uuid = "AABBCCDD-1234-5678-9abc-1234567890ab",
            DeviceId = "8:17", FileSystem = "ext4", Size = 1073741824, CanMount = true };
        Require(VolumeMount.CanMount(part) && VolumeMount.MountPoint(part) == "/mnt/snet-aabbccdd-1234-5678-9abc-1234567890ab", "fixed target");
        Require(VolumeMount.MountAsync(target, part, false, new CancellationToken(true)).IsCanceled, "cancel before SSH");
        foreach (var invalid in new[] { target with { SshVerified = false }, target with { Approved = false }, target with { Pin = "" } })
            Require(VolumeMount.MountAsync(invalid, part, false, CancellationToken.None).Exception?.InnerException is InvalidOperationException,
                "unverified connection blocked");

        foreach (var invalid in new[] {
            part with { CanMount = false }, part with { MountPoint = "/" }, part with { Path = "/dev/sda1" },
            part with { Name = "sdb", Path = "/dev/sdb" }, part with { Name = "dm-1", Path = "/dev/dm-1" },
            part with { Name = "sdb1\n", Path = "/dev/sdb1\n" }, part with { DeviceId = "8:17'" },
            part with { Size = 0 }, part with { FileSystem = "swap" }, part with { FileSystem = "ext4\n" },
            part with { Uuid = Guid.Empty.ToString() }, part with { Uuid = "../../mnt" }, part with { Uuid = part.Uuid[..35] + "'" }
        })
            Require(!VolumeMount.CanMount(invalid), "invalid device");
        var readOnly = part with { ReadOnly = true };
        Require(VolumeMount.CanMount(readOnly) &&
            VolumeMount.MountAsync(target, readOnly, true, CancellationToken.None).Exception?.InnerException is InvalidOperationException,
            "read-only device");

        var script = Decode(VolumeMount.Command(session, readOnly, false));
        Require(script.Contains("set -- 'sdb1' '8:17' 'aabbccdd-1234-5678-9abc-1234567890ab' 'ext4' '1073741824' 'ro'\n") &&
            script.Contains("elevate /usr/bin/python3 -I -S") && script.Contains("nosuid,nodev,noexec") &&
            script.Contains("noload") && script.Contains("norecovery") && !script.Contains(target.SudoPassword) &&
            !script.Contains("mkfs") && !script.Contains("/etc/fstab"), "protected one-shot mount");
        var nvme = part with { Name = "nvme0n1p2", Path = "/dev/nvme0n1p2", DeviceId = "259:2", FileSystem = "xfs" };
        Require(Decode(VolumeMount.Command(session, nvme, true)).Contains("'xfs' '1073741824' 'rw'"), "explicit read-write request");
        VolumeMount.CheckResult("SNET_MOUNTED");
        foreach (var code in new[] { "SNET_CHANGED", "SNET_BUSY", "SNET_DIRECTORY", "SNET_FAILED", "SNET_UNCERTAIN", "", "SNET_MOUNTED\n?" })
        {
            try { VolumeMount.CheckResult(code); }
            catch (IOException) { continue; }
            throw new InvalidOperationException("Unexpected mount success: " + code);
        }
    }

    /// <summary>从远程命令包装中还原脚本文本，仅在内存中检查。</summary>
    /// <param name="command">SSH 命令文本。</param>
    /// <returns>解码后的 Bash 脚本。</returns>
    static string Decode(string command)
    {
        int start = command.IndexOf("echo ", StringComparison.Ordinal) + 5;
        int end = command.IndexOf(" | base64", StringComparison.Ordinal);
        return Encoding.UTF8.GetString(Convert.FromBase64String(command[start..end]));
    }

    /// <summary>失败时报告具体检查项，不打印连接参数。</summary>
    /// <param name="ok">预期条件是否成立。</param>
    /// <param name="scenario">检查场景。</param>
    static void Require(bool ok, string scenario)
    {
        if (!ok)
            throw new InvalidOperationException("Volume mount: " + scenario);
    }
}
