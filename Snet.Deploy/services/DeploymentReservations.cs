namespace Snet.Deploy;

/// <summary>在 UI 调度线程上为整批目标预留执行权，阻止自动预检在后续批次抢占。</summary>
internal sealed class DeploymentReservations
{
    readonly Dictionary<Guid, CancellationTokenSource> pending = [];

    /// <summary>尚未交给发布流程或释放的预约数量。</summary>
    public int Count => pending.Count;

    /// <summary>按已确认的项目和最近发布结果筛选，诊断状态不会覆盖重试范围。</summary>
    /// <param name="scope">当前项目内的服务器。</param>
    /// <param name="retry">只发起上一次部署失败的目标。</param>
    /// <returns>按项目列表排列的部署目标快照。</returns>
    public static Target[] SelectTargets(IEnumerable<Target> scope, bool retry) =>
        scope.Where(target => !retry || target.LastDeployment == DeploymentOutcome.Failed).ToArray();

    /// <summary>判断主机是否仍在发布队列。</summary>
    /// <param name="target">主机的当前会话。</param>
    /// <returns>包含该主机时返回真。</returns>
    public bool Contains(Target target) => pending.ContainsKey(target.SessionId);

    /// <summary>一次性预约全部目标，遇到正在写入的主机时保持原队列不变。</summary>
    /// <param name="targets">已确认范围内的主机，调用方保证会话唯一。</param>
    /// <param name="busy">检测无法安全中断的用户操作。</param>
    /// <param name="token">用户取消批次或关闭窗口的令牌。</param>
    /// <returns>冲突的服务器，无冲突时为空。</returns>
    public Target? Reserve(IReadOnlyList<Target> targets, Func<Target, bool> busy, CancellationToken token)
    {
        var blocked = targets.FirstOrDefault(target => Contains(target) || busy(target));
        if (blocked != null)
            return blocked;
        foreach (var target in targets)
            pending.Add(target.SessionId, CancellationTokenSource.CreateLinkedTokenSource(token));
        return null;
    }

    /// <summary>读取一个预约的取消令牌。</summary>
    /// <param name="target">已预约的主机。</param>
    /// <returns>对单机和批次取消均有效的令牌。</returns>
    public CancellationToken Token(Target target) => pending[target.SessionId].Token;

    /// <summary>取消单机排队或正在执行的部署。</summary>
    /// <param name="target">要取消的主机。</param>
    public void Cancel(Target target) => pending.GetValueOrDefault(target.SessionId)?.Cancel();

    /// <summary>取消所有待发布目标，包括正在等待只读任务释放连接的单机请求。</summary>
    public void CancelAll()
    {
        foreach (var source in pending.Values.ToArray())
            source.Cancel();
    }

    /// <summary>释放本次请求拥有的预约，包括未开始的批次。</summary>
    /// <param name="targets">本次成功预约的全部目标。</param>
    public void Release(IEnumerable<Target> targets)
    {
        foreach (var target in targets)
            if (pending.Remove(target.SessionId, out var source))
                source.Dispose();
    }
}
