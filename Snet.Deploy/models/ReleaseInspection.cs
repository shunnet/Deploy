namespace Snet.Deploy;

/// <summary>只读核对得到的服务凭证与可恢复事务。</summary>
/// <param name="State">clean、busy、pending 或 manual。</param>
/// <param name="Receipt">当前经过验证的成功发布编号，空表示没有可验证的凭证。</param>
/// <param name="Pending">未完成的事务编号。</param>
/// <param name="Head">磁盘上的发布记录编号，即使服务已停止也不得误判为从未部署。</param>
/// <param name="Detail">远端核对摘要。</param>
internal sealed record ReleaseInspection(string State, Guid Receipt, Guid Pending, Guid Head, string Detail)
{
    /// <summary>拒绝不完整、未知或不匹配的恢复协议。</summary>
    /// <param name="raw">内置脚本返回文本。</param>
    /// <returns>可用于显示和对账的不可变快照。</returns>
    internal static ReleaseInspection Parse(string raw)
    {
        var lines = raw.ReplaceLineEndings("\n").Split('\n', 2);
        var header = lines[0].Split(' ');
        if (header.Length < 2 || header[0] != "SNET_INSPECT" || header.Length != (header[1] == "clean" ? 5 : 4) ||
            header[1] is not ("clean" or "busy" or "pending" or "manual"))
            throw new InvalidDataException(App.Translate("ReceiptMalformed"));
        static Guid Id(string value) => value == "-" ? Guid.Empty :
            Guid.TryParseExact(value, "N", out var id) && id != Guid.Empty ? id :
            throw new InvalidDataException(App.Translate("ReceiptMalformed"));
        var result = new ReleaseInspection(header[1], Id(header[2]), Id(header[3]),
            header.Length == 5 ? Id(header[4]) : Guid.Empty, lines.Length == 2 ? lines[1].Trim() : "");
        if ((result.State == "pending") != (result.Pending != Guid.Empty) ||
            result.Receipt != Guid.Empty && result.Receipt != result.Head)
            throw new InvalidDataException(App.Translate("ReceiptMalformed"));
        return result;
    }

    /// <summary>仅由经过校验的服务器服务字段构建只读检查，不执行运行时安装。</summary>
    /// <param name="target">已绑定目标。</param>
    /// <param name="remote">同一主机上的 SSH 连接。</param>
    /// <param name="token">取消请求。</param>
    /// <returns>锁内读取的服务状态。</returns>
    internal static async Task<ReleaseInspection> ReadAsync(Target target, Remote remote, CancellationToken token)
    {
        target.Validate();
        var command = Remote.Script("deploy", Remote.ServiceVariables(target) + $"entry='{target.Entry}'\naction=inspect\n");
        return Parse(await remote.RunAsync(command, token, 30).ConfigureAwait(false));
    }

    /// <summary>只允许恢复刚刚经用户确认的那笔事务，脚本持锁再次核验现场。</summary>
    /// <param name="target">已绑定的服务器服务。</param>
    /// <param name="remote">当前连接。</param>
    /// <param name="token">取消请求。</param>
    /// <returns>恢复后的服务凭证。</returns>
    internal async Task<ReleaseInspection> RecoverAsync(Target target, Remote remote, CancellationToken token)
    {
        target.Validate();
        if (State != "pending" || Pending == Guid.Empty)
            throw new InvalidOperationException(App.Translate("RecoveryManual"));
        var command = Remote.Script("deploy", Remote.ServiceVariables(target) +
            $"entry='{target.Entry}'\naction=recover\nid={Pending:N}\n" + remote.AdminPrefix());
        await remote.RunAsync(command, token, 240, !target.UserService).ConfigureAwait(false);
        return await ReadAsync(target, remote, token).ConfigureAwait(false);
    }
}
