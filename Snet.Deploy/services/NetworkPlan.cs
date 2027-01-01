using System.Text;
using System.Text.Json;

namespace Snet.Deploy;

/// <summary>以固定主机指纹访问 Netplan。试运行与确认分别建立 SSH 连接，超时恢复由服务器独立执行。</summary>
internal static class NetworkPlan
{
    private static readonly Lazy<string> program = new(LoadProgram);

    /// <summary>只读取程序集中的受信任脚本，避免依赖客户端工作目录。</summary>
    /// <returns>供远端 Python 隔离模式加载的脚本字节。</returns>
    private static string LoadProgram()
    {
        using var source = typeof(NetworkPlan).Assembly.GetManifestResourceStream("Snet.Deploy.netplan.py")
            ?? throw new InvalidDataException(App.Translate("MissingNetplanScript"));
        using var data = new MemoryStream();
        source.CopyTo(data);
        return Convert.ToBase64String(data.ToArray());
    }

    /// <summary>参数只作为 JSON 数据传递，sudo 凭据由现有 SSH 标准输入通道提供。</summary>
    /// <param name="remote">已绑定目标的会话。</param>
    /// <param name="action">受支持的网络操作。</param>
    /// <param name="request">本次操作的数据，不含任何登录凭据。</param>
    /// <returns>传给 SSH 的命令。</returns>
    internal static string Command(Remote remote, string action, object request)
    {
        if (action is not ("read" or "apply" or "confirm" or "rollback"))
            throw new ArgumentOutOfRangeException(nameof(action));
        var data = Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(request));
        var script = remote.AdminPrefix(true) +
            $"elevate /usr/bin/python3 -I -c \"import base64; SNET_SOURCE=base64.b64decode('{program.Value}');exec(SNET_SOURCE)\" {action} '{data}' \"$SSH_CONNECTION\"";
        return "bash -c \"$(echo " + Convert.ToBase64String(Encoding.UTF8.GetBytes(script)) + " | base64 -d)\"";
    }

    /// <summary>读取实时地址后再合并已保存的设置。没有管理权限时仍提供只读清单。</summary>
    /// <param name="remote">当前选中服务器的已授权客户端。</param>
    /// <param name="token">切换主机或关闭窗口时取消。</param>
    /// <returns>不含认证信息的网络快照。</returns>
    public static async Task<NetworkSnapshot> ReadAsync(Remote remote, CancellationToken token)
    {
        var live = await remote.RunAsync(Remote.Script("network"), token).ConfigureAwait(false);
        string? saved;
        try
        {
            saved = await remote.RunAsync(Command(remote, "read", new { }), token, admin: true).ConfigureAwait(false);
        }
        catch (Exception error) when (error is TimeoutException or Renci.SshNet.Common.SshOperationTimeoutException)
        {
            // 运行信息已经成功读取。持久配置超时只能查看，不重复发送 sudo 请求。
            saved = "{\"error\":\"timeout\"}";
        }
        catch (Exception) when (!token.IsCancellationRequested && remote.IsConnected)
        {
            saved = "{\"error\":\"permission\"}";
        }
        token.ThrowIfCancellationRequested();
        return NetworkInventory.Parse(live, saved);
    }

    /// <summary>使用独立的服务器超时保护试用一次变更。第二条 SSH 连接核验成功后才能持久化。</summary>
    /// <param name="target">已连接并核对指纹的服务器。</param>
    /// <param name="snapshot">用户确认前读取的配置版本。</param>
    /// <param name="adapter">所选网卡。</param>
    /// <param name="oldAddress">原固定地址，新增时为空。</param>
    /// <param name="newAddress">目标固定地址，删除时为空。</param>
    /// <param name="token">工作台任务令牌。</param>
    /// <returns>服务器上的配置备份路径。</returns>
    public static async Task<string> ApplyAsync(Target target, NetworkSnapshot snapshot, NetworkAdapterInfo adapter,
        string oldAddress, string newAddress, CancellationToken token)
    {
        target.RequireVerifiedConnection();
        string error = NetworkAddressRules.Validate(snapshot, adapter, oldAddress, newAddress);
        if (error.Length != 0)
            throw new InvalidDataException(error);
        var request = new { device = adapter.Name, revision = snapshot.Revision, old = oldAddress, @new = newAddress, id = Guid.NewGuid().ToString("N") };
        await using var first = new Remote(target);
        await first.OpenShellAsync(token).ConfigureAwait(false);
        var result = await first.RunAsync(Command(first, "apply", request), token, 80, true).ConfigureAwait(false);
        string backup = GetBackup(result);
        bool restored = false;
        try
        {
            await using var second = new Remote(target);
            await second.OpenShellAsync(token);
            var confirmed = await second.RunAsync(Command(second, "confirm", request), token, 25, true);
            using var receipt = JsonDocument.Parse(confirmed);
            restored = receipt.RootElement.TryGetProperty("error", out var code) && code.GetString() == "reverted";
            if (restored)
                throw new IOException(App.Format("VerificationFailedOriginalSettingsRestoredBackupFormat", backup));
            string saved = GetBackup(confirmed);
            if (saved != backup)
                throw new InvalidDataException(App.Translate("BackupConfirmationDoNotMatch"));
            return saved;
        }
        catch (Exception failure) when (!restored)
        {
            // 确认失败时尽量立即撤销。即使 SSH 已中断，服务器上的定时任务仍然独立运行。
            try
            {
                using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(60));
                await using var rollback = new Remote(target);
                var reply = await rollback.RunAsync(Command(rollback, "rollback", request), limit.Token, 55, true);
                GetBackup(reply);
            }
            catch (Exception)
            {
                throw new IOException(App.Format("ConfirmationUnavailableRecoveryRequestedReconnectAfterFormat", backup), failure);
            }
            throw new IOException(App.Format("NewSSHVerificationFailedChangesRevertedFormat", backup), failure);
        }
    }

    /// <summary>拒绝错误或不完整的回执，仅显示可识别的错误，不输出服务器配置。</summary>
    /// <param name="json">事务脚本的单行回执。</param>
    /// <returns>备份路径。</returns>
    internal static string GetBackup(string json)
    {
        using var response = JsonDocument.Parse(json);
        var root = response.RootElement;
        if (root.TryGetProperty("error", out var error))
            throw new InvalidDataException(DescribeError(error.GetString()));
        const string prefix = "/var/lib/snet-deploy-network/";
        if (!root.TryGetProperty("backup", out var path) || path.ValueKind != JsonValueKind.String ||
            path.GetString() is not { } backup || !backup.StartsWith(prefix, StringComparison.Ordinal) ||
            backup.Length != prefix.Length + 32 || !backup[prefix.Length..].All(char.IsAsciiHexDigitLower))
            throw new InvalidDataException(App.Translate("BackupPathUnavailableVerifyServerSettings"));
        return backup;
    }

    /// <summary>翻译服务器返回的固定错误码。</summary>
    /// <param name="code">无敏感信息的错误标识。</param>
    /// <returns>操作失败的原因和可行的恢复方式。</returns>
    private static string DescribeError(string? code) => code switch
    {
        "stale" => App.Translate("ConfigurationChangedRefreshTryAgain"),
        "busy" => App.Translate("AnotherNetworkChangeProgress"),
        "duplicate" => App.Translate("AddressAlreadyUseChooseAnotherIP"),
        "ssh_protected" => App.Translate("CurrentSSHAddressProtected"),
        "missing_arping" => App.Translate("InstallIputilsArpingCheckAddressConflicts"),
        "arp_unavailable" => App.Translate("CannotCheckConflictsCheckLinkArping"),
        "timer_failed" => App.Translate("CouldNotArmAutomaticRollbackNo"),
        "invalid_request" or "invalid_address" => App.Translate("InvalidAddressOrRequestRefreshCheck"),
        "generate_failed" or "invalid_config" => App.Translate("NetplanValidationFailed"),
        "expired" => App.Translate("TrialExpiredRefreshCheckSettings"),
        "rollback_failed" => App.Translate("RecoveryFailedCheckBackupServerConsole"),
        "apply_failed" or "verify_failed" or "write_failed" => App.Translate("NetworkChangesCouldNotAppliedOr"),
        _ => App.Translate("CannotChangeInterfaceCheckNetplanPrivileges")
    };
}
