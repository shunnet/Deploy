namespace Snet.Deploy;

/// <summary>跨项目的托盘即时统计，不受主窗口搜索、分页和选择状态影响。</summary>
/// <param name="Total">已配置的服务器总数。</param>
/// <param name="Online">已核验连接的服务器数。</param>
/// <param name="Deploying">正在部署的服务器数。</param>
/// <param name="Transferring">正在进行文件传输的服务器数。</param>
/// <param name="Failed">异常服务器数，包括掉线与上次部署失败，每台只计一次。</param>
/// <param name="Indicator">当前优先级最高的图标状态。</param>
internal readonly record struct TrayStatus(int Total, int Online, int Deploying, int Transferring, int Failed, TrayIndicator Indicator)
{
    /// <summary>按固定优先级选择主状态，避免并发任务覆盖故障提示。</summary>
    /// <param name="total">服务器总数。</param>
    /// <param name="online">在线数。</param>
    /// <param name="deploying">部署数。</param>
    /// <param name="transferring">传输数。</param>
    /// <param name="failed">异常数。</param>
    /// <returns>当前统计和图标状态。</returns>
    internal static TrayStatus Create(int total, int online, int deploying, int transferring, int failed) =>
        new(total, online, deploying, transferring, failed, failed > 0 ? TrayIndicator.Error :
            deploying > 0 ? TrayIndicator.Deploying : transferring > 0 ? TrayIndicator.Transfer :
            online > 0 ? TrayIndicator.Online : TrayIndicator.Idle);
}
