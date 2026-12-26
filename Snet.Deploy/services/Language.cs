namespace Snet.Deploy;

/// <summary>
/// 桥接 Snet.Core 的语言设置和工作台文案。
/// </summary>
internal static class Language
{
    /// <summary>当前界面是否使用英文，设置时同步 Snet.Core 语言与当前文化。</summary>
    public static bool English
    {
        get => Snet.Core.handler.LanguageHandler.GetLanguage() == Snet.Model.@enum.LanguageType.en;
        set => Snet.Core.handler.LanguageHandler.SetLanguage(value ? Snet.Model.@enum.LanguageType.en : Snet.Model.@enum.LanguageType.zh);
    }

    /// <summary>
    /// 根据 Snet.Core 当前语言选择中英文文案。
    /// </summary>
    /// <param name="chinese">简体中文文本。</param>
    /// <param name="english">英文文本。</param>
    /// <returns>处理后的文本。</returns>
    public static string Translate(string chinese, string english) => English ? english : chinese;

    /// <summary>
    /// 将内部状态转换为展示文本，不修改内部状态标识。
    /// </summary>
    /// <param name="text">输入或显示文本。</param>
    /// <returns>处理后的文本。</returns>
    public static string Display(string text) => !English ? text : text switch
    {
        "离线" => "Offline",
        "待连接" => "Pending",
        "尚未检查" => "Not checked",
        "已完成" => "Done",
        "已取消" => "Cancelled",
        "部署中" => "Deploying",
        "部署失败" => "Deploy failed",
        "操作失败" => "Failed",
        "连接中" => "Connecting",
        "已连接" => "Online",
        "预检中" => "Checking",
        "预检通过" => "Ready",
        "已部署" => "Deployed",
        "查询中" => "Reading",
        "回滚中" => "Restoring",
        "启动服务" => "Start service",
        "停止服务" => "Stop service",
        "重启服务" => "Restart service",
        "重载服务配置" => "Reload service configuration",
        "重载 systemd 配置" => "Reload systemd",
        "启用开机自启" => "Enable at boot",
        "禁用开机自启" => "Disable at boot",
        "查看服务状态" => "Service status",
        "实时状态" => "Watch status",
        "实时服务日志" => "Follow logs",
        "最近 50 行日志" => "Last 50 lines",
        "监控一号" => "Monitor 01",
        "监控二号" => "Monitor 02",
        "东区节点" => "East node",
        "西区节点" => "West node",
        "南区节点" => "South node",
        "北区节点" => "North node",
        "厂区节点" => "Plant node",
        "仓储节点" => "Storage node",
        "可视化监控平台" => "Visual monitoring",
        "数据采集服务" => "Data acquisition",
        _ => text
    };

}
