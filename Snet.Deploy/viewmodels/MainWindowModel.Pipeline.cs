namespace Snet.Deploy;

/// <summary>根据实际部署进度更新当前服务器的步骤条和项目统计。</summary>
internal sealed partial class MainWindowModel
{
    /// <summary>统计按项目计算，搜索和分页不改变部署范围。</summary>
    public string Summary
    {
        get
        {
            int count = 0, running = 0, failed = 0;
            foreach (var target in Visible())
            {
                count++;
                if (target.LastDeployment == DeploymentOutcome.Running)
                    running++;
                if (target.LastDeployment == DeploymentOutcome.Failed)
                    failed++;
            }
            return Translate($"共 {count} 台     ·     部署中 {running}     ·     失败 {failed}", $"{count} servers     ·     {running} deploying     ·     {failed} failed");
        }
    }

    /// <summary>当前服务器状态提示显示正在执行的步骤。</summary>
    public string CurrentStage => Current is { LastDeployment: DeploymentOutcome.Failed or DeploymentOutcome.Cancelled } target
        ? target.LastDeploymentError
        : Current is not { LastDeployment: DeploymentOutcome.Running } ? ActivePackage : Current.Stage switch
    {
        1 => Translate("环境预检", "Preflight"),
        2 => Translate("生成部署包", "Build ZIP"),
        3 => Translate("上传", "Upload"),
        4 => Translate("安装与验证", "Install and verify"),
        5 => Translate("已部署", "Deployed"),
        _ => ActivePackage
    };

    /// <summary>批量部署时仅刷新可见目标的步骤。</summary>
    /// <param name="target">正在发布的主机。</param>
    /// <param name="stage">当前发布步骤序号。</param>
    /// <param name="interrupted">当前步骤是否发生中断。</param>
    void Advance(Target target, int stage, bool interrupted = false)
    {
        target.Stage = stage;
        target.Interrupted = interrupted;
        if (ReferenceEquals(Current, target))
            OnPropertyChanged(nameof(CurrentStage));
    }
}
