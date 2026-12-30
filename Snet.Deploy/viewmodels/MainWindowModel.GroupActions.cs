namespace Snet.Deploy;

/// <summary>从当前项目树启动服务器编辑和独立范围的批量运维。</summary>
internal sealed partial class MainWindowModel
{
    /// <summary>树被刷新、折叠或切换模式后，旧菜单不得继续操作之前的节点。</summary>
    /// <param name="node">打开菜单时的节点实例。</param>
    /// <returns>节点仍在当前树的可见列表中且工作台空闲时返回真。</returns>
    internal bool IsActiveGroupNode(ServerGroupNode node) =>
        TreeMode && !closing && !loading && !saving && !readOnly &&
        nodes.GetValueOrDefault(node.Location) == node && ServerEntries.Contains(node);

    /// <summary>从树节点新建服务器，沿用标准编辑器的校验、连接测试与保存限制。</summary>
    /// <param name="node">所在项目、分组或未分组节点。</param>
    /// <returns>编辑器关闭或入口失效后完成的任务。</returns>
    internal Task AddGroupServerAsync(ServerGroupNode node) => RunGuardedAsync(() =>
    {
        if (IsActiveGroupNode(node))
            EditServer(null, location: node.Location);
        return Task.CompletedTask;
    });

    /// <summary>仅预填项目和归属路径，项目根与虚拟未分组都对应空路径。</summary>
    /// <param name="connection">新建服务器的独立编辑副本。</param>
    /// <param name="location">发起操作的树节点位置。</param>
    internal static void PrefillServerGroup(ConnectionSettings connection, ServerGroupPath location)
    {
        connection.Project = location.Project;
        connection.GroupPath = location.Path == "/" ? "" : location.Path;
    }

    /// <summary>按最终保存的位置展开新服务器的所有祖先，保留其他分支的折叠偏好。</summary>
    /// <param name="target">已保存的服务器。</param>
    void RevealGroupServer(Target target)
    {
        string path = target.GroupPath == "" ? "/" : target.GroupPath;
        if (collapsedGroups.RemoveWhere(key => key.Project == target.Project &&
            (key.Path == "" || ServerGroups.Contains(path, key.Path))) > 0)
            QueueServerView();
    }

    /// <summary>限定运维候选设备，不预先勾选或执行任何任务。</summary>
    /// <param name="node">项目根、完整分组路径或虚拟未分组节点。</param>
    /// <returns>运维窗口关闭或入口失效后完成的任务。</returns>
    internal Task OpenGroupMaintenanceAsync(ServerGroupNode node) =>
        RunGuardedAsync(() => OpenMaintenanceAsync(node));

    /// <summary>按项目和完整路径确定设备归属，不依赖搜索结果、分页或展开状态。</summary>
    /// <param name="server">工作区中的服务器。</param>
    /// <param name="location">树节点的项目与路径。</param>
    /// <returns>项目根包含全项目，普通分组包含下级，未分组只包含空路径设备。</returns>
    internal static bool InMaintenanceGroup(Target server, ServerGroupPath location) =>
        server.Project == location.Project && (location.Path switch
        {
            "" => true,
            "/" => server.GroupPath == "",
            _ => ServerGroups.Contains(server.GroupPath, location.Path)
        });
}
