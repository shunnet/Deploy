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
                if (target.State == "部署中")
                    running++;
                if (target.State == "部署失败")
                    failed++;
            }
            return Translate($"共 {count} 台     ·     部署中 {running}     ·     失败 {failed}", $"{count} servers     ·     {running} deploying     ·     {failed} failed");
        }
    }

    /// <summary>当前服务器状态提示显示正在执行的步骤。</summary>
    public string CurrentStage => Current?.Stage switch
    {
        1 => Translate("环境预检", "Preflight"),
        2 => Translate("生成部署包", "Build ZIP"),
        3 => Translate("上传", "Upload"),
        4 => Translate("安装与验证", "Install and verify"),
        5 => Translate("已部署", "Deployed"),
        _ => ActivePackage
    };

    /// <summary>批量部署时仅刷新可见目标的步骤。</summary>
    void Advance(Target target, int stage, bool interrupted = false)
    {
        target.Stage = stage;
        target.Interrupted = interrupted;
        if (ReferenceEquals(Current, target))
            OnPropertyChanged(nameof(CurrentStage));
    }
}
