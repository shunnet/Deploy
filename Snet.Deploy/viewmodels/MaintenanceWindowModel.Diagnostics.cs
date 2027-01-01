namespace Snet.Deploy;

/// <summary>从服务器菜单启动与批量运维共用调度、取消和报告导出的单项只读诊断。</summary>
internal sealed partial class MaintenanceWindowModel
{
    /// <summary>拒绝范围不明确或包已变更的入口，运行完直接展示可复制的脱敏明细。</summary>
    /// <returns>选中单项结果后的任务。</returns>
    internal async Task DiagnoseCurrentAsync()
    {
        if (!Editable || engine.Hosts.Count != 1 || engine.Packages.Count != 1 ||
            engine.Hosts[0].ActivePackageId != engine.Packages[0].Id ||
            !engine.Hosts[0].PackageIds.Contains(engine.Packages[0].Id))
        {
            Notice = App.Translate("ServerAssignmentOrConnectionChangedReview");
            return;
        }
        foreach (var item in Tasks)
            item.Selected = item.Task == MaintenanceTask.Diagnostics;
        Package = Packages.Single(item => item.Id == engine.Packages[0].Id);
        UpdateFields();
        Targets.SelectVisibleCommand.Execute(null);
        await ExecuteAsync(false);
        if (Results.Count == 1)
            Selected = Results[0];
    }
}
