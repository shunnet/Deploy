namespace Snet.Deploy;

/// <summary>只读命令白名单与可选服务操作。编号与语言无关，命令修改后失去内置信任。</summary>
internal static class QuickBuiltins
{
    private static readonly IReadOnlyDictionary<Guid, QuickCommand> chinese = Create(false);
    private static readonly IReadOnlyDictionary<Guid, QuickCommand> english = Create(true);

    /// <summary>当前语言的默认目录。</summary>
    internal static IReadOnlyDictionary<Guid, QuickCommand> All => English ? english : chinese;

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
        string Local(string zh, string en) => isEnglish ? en : zh;
        string group = Local("系统管理", "System");
        string icon = "Server";
        void Add(int key, string zh, string en, string script, bool batch = true, bool admin = false, string note = "")
        {
            var id = Guid.Parse($"3127f12e-c0de-4c43-8585-{key:D12}");
            items.Add(id, new QuickCommand
            {
                Id = id, Group = group, Name = Local(zh, en), Icon = icon, Description = note, Command = script,
                RequiresAdmin = admin, RequiresConfirmation = admin, AllowBatch = batch
            });
        }
        Add(1, "系统版本", "OS release", "cat /etc/os-release");
        Add(2, "内核与架构", "Kernel and architecture", "uname -srm");
        Add(3, "运行时间", "Uptime", "uptime");
        Add(4, "最近系统日志", "Recent system log", "journalctl --no-pager -n 50");
        Add(5, "时间同步状态", "Time synchronization", "timedatectl --no-pager status");
        Add(6, "可用更新", "Available updates", "apt list --upgradable 2>/dev/null | head -n 100");
        group = Local("CPU 与内存", "CPU and memory");
        icon = "Memory";
        Add(11, "处理器与核心数", "CPU and cores", "lscpu");
        Add(12, "负载与占用", "System load", "top -b -n 1 | head -n 15");
        Add(13, "内存与交换区", "Memory and swap", "free -h");
        group = "GPU / CUDA";
        icon = "Chip";
        Add(21, "GPU 与驱动", "GPU and driver", "nvidia-smi --query-gpu=name,driver_version --format=csv");
        Add(22, "GPU 与显存占用", "GPU and VRAM usage", "nvidia-smi --query-gpu=name,utilization.gpu,memory.used,memory.total,temperature.gpu --format=csv");
        Add(23, "GPU 计算进程", "GPU compute processes", "nvidia-smi --query-compute-apps=pid,process_name,used_memory --format=csv");
        Add(24, "CUDA 工具包版本", "CUDA toolkit", "nvcc --version");
        group = Local("磁盘", "Disks");
        icon = "Harddisk";
        Add(31, "磁盘与挂载点", "Disks and mounts", "lsblk -o NAME,MODEL,SIZE,TYPE,FSTYPE,MOUNTPOINTS");
        Add(32, "文件系统容量", "Filesystem capacity", "df -hT -l");
        Add(33, "磁盘健康状态", "Disk health",
            "lsblk -dnpo NAME,TYPE | while read -r disk kind; do if [ \"$kind\" = disk ]; then echo \"$disk\"; smartctl -H \"$disk\"; fi; done",
            false, true, Local("需已安装 smartmontools。仅读取状态，不启动自检。", "Requires smartmontools. Reads status without starting a test."));
        group = Local("网络", "Network");
        icon = "LanConnect";
        Add(41, "网卡与 IP", "Interfaces and IP", "ip -br address");
        Add(42, "DNS 配置", "DNS configuration", "resolvectl --no-pager status");
        Add(43, "默认网关", "Default gateway", "ip route show default");
        Add(44, "本机监听端口", "Local listeners", "ss -lntu");
        Add(45, "网卡流量", "Interface traffic", "ip -s link");
        group = ".NET";
        icon = "CubeOutline";
        Add(51, "SDK 列表", "Installed SDKs", "{{DotnetPath}} --list-sdks");
        Add(52, "运行时列表", "Installed runtimes", "{{DotnetPath}} --list-runtimes");
        Add(53, "dotnet 路径", "dotnet path", "command -v dotnet || ls /usr/share/dotnet/dotnet");
        group = Local("应用管理", "Application");
        icon = "PackageVariantClosed";
        Add(61, "当前服务状态", "Service status", "systemctl --no-pager status -- {{ServiceUnit}}");
        Add(62, "最近服务日志", "Recent service log", "journalctl --no-pager -n 50 -u {{ServiceUnit}}");
        Add(63, "实时服务日志", "Follow service log", "journalctl -n 50 -f -u {{ServiceUnit}}", false, false,
            Local("按 Ctrl+C 停止跟随。", "Press Ctrl+C to stop following."));
        Add(64, "当前发布版本", "Current release", "printf '%s\\n' {{Version}}");
        Add(65, "当前监听端口", "Configured port", "ss -lnt sport = :{{ListenPort}}");
        Add(66, "启动当前服务", "Start service", "systemctl start -- {{ServiceUnit}}", false, true);
        Add(67, "停止当前服务", "Stop service", "systemctl stop -- {{ServiceUnit}}", false, true);
        Add(68, "重启当前服务", "Restart service", "systemctl restart -- {{ServiceUnit}}", false, true);
        return items;
    }
}
