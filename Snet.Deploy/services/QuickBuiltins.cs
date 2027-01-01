using System.Globalization;

namespace Snet.Deploy;

/// <summary>只读命令白名单与可选服务操作。编号与语言无关，命令修改后失去内置信任。</summary>
internal static class QuickBuiltins
{
    static readonly System.Resources.ResourceManager resources = new("Snet.Deploy.Language", typeof(App).Assembly);
    private static readonly IReadOnlyDictionary<Guid, QuickCommand> chinese = Create(false);
    private static readonly IReadOnlyDictionary<Guid, QuickCommand> english = Create(true);

    /// <summary>当前语言的默认目录。</summary>
    internal static IReadOnlyDictionary<Guid, QuickCommand> All => App.English ? english : chinese;

    /// <summary>核对命令文本及权限，名称、文件夹或图标不能用于伪造可信命令。</summary>
    /// <param name="candidate">待核对的命令。</param>
    /// <returns>与受信程序定义匹配的命令，否则为空。</returns>
    internal static QuickCommand? Find(QuickCommand candidate) =>
        All.TryGetValue(candidate.Id, out var item) && item.Command == candidate.Command &&
        item.RequiresAdmin == candidate.RequiresAdmin && item.RequiresConfirmation == candidate.RequiresConfirmation &&
        item.AllowBatch == candidate.AllowBatch ? item : null;

    /// <summary>生成不会因翻译或重排序改变编号的内置目录。</summary>
    /// <param name="isEnglish">是否生成英文标题。</param>
    /// <returns>按稳定编号索引的内置模板。</returns>
    private static IReadOnlyDictionary<Guid, QuickCommand> Create(bool isEnglish)
    {
        Dictionary<Guid, QuickCommand> items = [];
        var culture = CultureInfo.GetCultureInfo(isEnglish ? "en" : "zh");
        string Local(string key) => resources.GetString(key, culture) ?? key;
        string group = Local("系统管理");
        string icon = "Server";
        void Add(int key, string nameKey, string script, bool batch = true, bool admin = false, string note = "")
        {
            var id = Guid.Parse($"3127f12e-c0de-4c43-8585-{key:D12}");
            items.Add(id, new QuickCommand
            {
                Id = id, Group = group, Name = Local(nameKey), Icon = icon, Description = note, Command = script,
                RequiresAdmin = admin, RequiresConfirmation = admin, AllowBatch = batch
            });
        }
        Add(1, "系统版本", "cat /etc/os-release");
        Add(2, "内核与架构", "uname -srm");
        Add(3, "运行时间", "uptime");
        Add(4, "最近系统日志", "journalctl --no-pager -n 50");
        Add(5, "时间同步状态", "timedatectl --no-pager status");
        Add(6, "可用更新", "apt list --upgradable 2>/dev/null | head -n 100");
        group = Local("CPUMemory");
        icon = "Memory";
        Add(11, "处理器与核心数", "lscpu");
        Add(12, "负载与占用", "top -b -n 1 | head -n 15");
        Add(13, "内存与交换区", "free -h");
        group = "GPU / CUDA";
        icon = "Chip";
        Add(21, "GPUDriver", "nvidia-smi --query-gpu=name,driver_version --format=csv");
        Add(22, "GPUVRAMUsage", "nvidia-smi --query-gpu=name,utilization.gpu,memory.used,memory.total,temperature.gpu --format=csv");
        Add(23, "GPUComputeProcesses", "nvidia-smi --query-compute-apps=pid,process_name,used_memory --format=csv");
        Add(24, "CUDAToolkit", "nvcc --version");
        group = Local("磁盘");
        icon = "Harddisk";
        Add(31, "磁盘与挂载点", "lsblk -o NAME,MODEL,SIZE,TYPE,FSTYPE,MOUNTPOINTS");
        Add(32, "文件系统容量", "df -hT -l");
        Add(33, "磁盘健康状态",
            "lsblk -dnpo NAME,TYPE | while read -r disk kind; do if [ \"$kind\" = disk ]; then echo \"$disk\"; smartctl -H \"$disk\"; fi; done",
            false, true, Local("RequiresSmartmontoolsReadsStatusWithoutStarting"));
        group = Local("网络");
        icon = "LanConnect";
        Add(41, "InterfacesIP", "ip -br address");
        Add(42, "DNSConfiguration", "resolvectl --no-pager status");
        Add(43, "DefaultGateway", "ip route show default");
        Add(44, "本机监听端口", "ss -lntu");
        Add(45, "网卡流量", "ip -s link");
        group = ".NET";
        icon = "CubeOutline";
        Add(51, "InstalledSDKs", "{{DotnetPath}} --list-sdks");
        Add(52, "运行时列表", "{{DotnetPath}} --list-runtimes");
        Add(53, "DotnetPath", "command -v dotnet || ls /usr/share/dotnet/dotnet");
        group = Local("应用管理");
        icon = "PackageVariantClosed";
        Add(61, "当前服务状态", "systemctl --no-pager status -- {{ServiceUnit}}");
        Add(62, "最近服务日志", "journalctl --no-pager -n 50 -u {{ServiceUnit}}");
        Add(63, "FollowServiceLog", "journalctl -n 50 -f -u {{ServiceUnit}}", false, false,
            Local("PressCtrlCStopFollowing"));
        Add(64, "当前发布版本", "printf '%s\\n' {{Version}}");
        Add(65, "当前监听端口", "ss -lnt sport = :{{ListenPort}}");
        Add(66, "启动当前服务", "systemctl start -- {{ServiceUnit}}", false, true);
        Add(67, "停止当前服务", "systemctl stop -- {{ServiceUnit}}", false, true);
        Add(68, "重启当前服务", "systemctl restart -- {{ServiceUnit}}", false, true);
        return items;
    }
}
