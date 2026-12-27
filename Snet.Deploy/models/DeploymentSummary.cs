namespace Snet.Deploy;

/// <summary>当前项目范围内的部署计数，供状态栏一次性更新。</summary>
/// <param name="Total">包含所有分页和被搜索条件隐藏的服务器总数。</param>
/// <param name="Running">正在部署的服务器数量。</param>
/// <param name="Failed">最近一次部署失败的服务器数量。</param>
internal sealed record DeploymentSummary(int Total, int Running, int Failed);
