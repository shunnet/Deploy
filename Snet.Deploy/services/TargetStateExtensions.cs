namespace Snet.Deploy;

/// <summary>按显示时的界面语言解析服务器状态，不翻译用户输入或远端返回的文本。</summary>
internal static class TargetStateExtensions
{
    /// <summary>生成服务器列表、托盘与日志共用的状态说明。</summary>
    /// <param name="state">服务器当前状态。</param>
    /// <param name="userService">用户级服务显示登录自启动，系统级服务显示开机自启动。</param>
    /// <returns>当前界面语言下的状态说明。</returns>
    internal static string Text(this TargetState state, bool userService = false) => state switch
    {
        TargetState.Pending => App.Translate("待连接"),
        TargetState.Offline => App.Translate("离线"),
        TargetState.Completed => App.Translate("已完成"),
        TargetState.Cancelled => App.Translate("已取消"),
        TargetState.Deploying => App.Translate("部署中"),
        TargetState.DeploymentFailed => App.Translate("TargetDeployFailed"),
        TargetState.Failed => App.Translate("操作失败"),
        TargetState.Connecting => App.Translate("连接中"),
        TargetState.Transferring => App.Translate("传输中"),
        TargetState.ManagingFiles => App.Translate("管理文件"),
        TargetState.Extracting => App.Translate("解压中"),
        TargetState.ConfiguringNetwork => App.Translate("设置网络"),
        TargetState.Connected => App.Translate("Online"),
        TargetState.Checking => App.Translate("预检中"),
        TargetState.Comparing => App.Translate("ReleasePreview"),
        TargetState.InspectingRelease => App.Translate("RecoveryCheck"),
        TargetState.Ready => App.Translate("TargetReady"),
        TargetState.Deployed => App.Translate("已部署"),
        TargetState.Restoring => App.Translate("回滚中"),
        TargetState.StartService => App.Translate("启动服务"),
        TargetState.StopService => App.Translate("停止服务"),
        TargetState.RestartService => App.Translate("重启服务"),
        TargetState.ReloadService => App.Translate("重载服务配置"),
        TargetState.ReloadSystemd => App.Translate("ReloadSystemd"),
        TargetState.EnableService => userService ? App.Translate("启用登录自启") : App.Translate("启用开机自启"),
        TargetState.DisableService => userService ? App.Translate("禁用登录自启") : App.Translate("禁用开机自启"),
        TargetState.ServiceStatus => App.Translate("查看服务状态"),
        TargetState.WatchService => App.Translate("实时状态"),
        TargetState.FollowLogs => App.Translate("实时服务日志"),
        TargetState.RecentLogs => App.Translate("Last50Lines"),
        _ => throw new ArgumentOutOfRangeException(nameof(state))
    };
}
