namespace Snet.Deploy;

/// <summary>根据实际部署进度更新当前服务器的步骤条和项目统计。</summary>
internal sealed partial class MainWindowModel
{
    /// <summary>统计按项目计算，搜索和分页不改变部署范围。</summary>
    public DeploymentSummary Summary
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
            return new DeploymentSummary(count, running, failed);
        }
    }

    /// <summary>当前服务器状态提示显示正在执行的步骤。</summary>
    public string CurrentStage => Current is { LastDeployment: DeploymentOutcome.Failed or DeploymentOutcome.Cancelled } target
        ? target.LastDeploymentError
        : Current is not { LastDeployment: DeploymentOutcome.Running } ? ActivePackage : DeploymentStage(Current.Stage) ?? ActivePackage;

    /// <summary>为工作台与托盘提供一致的部署阶段文本。</summary>
    /// <param name="stage">当前步骤序号。</param>
    /// <returns>当前界面语言的阶段名称，尚未进入任何阶段时为空。</returns>
    static string? DeploymentStage(int stage) => stage switch
    {
        1 => Translate("环境预检", "Preflight"),
        2 => Translate("生成部署包", "Build ZIP"),
        3 => Translate("上传", "Upload"),
        4 => Translate("安装与验证", "Install and verify"),
        5 => Translate("已部署", "Deployed"),
        _ => null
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
