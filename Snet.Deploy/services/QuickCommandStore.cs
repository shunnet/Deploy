using System.Text.Json;

namespace Snet.Deploy;

/// <summary>命令库的不可变快照。内置命令由程序维护，外部文件只作为待审核的自定义命令输入。</summary>
internal sealed record QuickCommandStore
{
    private const int maximumBytes = 4 * 1024 * 1024;
    private static readonly string storagePath = Path.Combine(Config.Root, "commands.json");
    private static readonly JsonSerializerOptions options = new() { WriteIndented = true, MaxDepth = 8 };

    /// <summary>可用于新建命令的图标名，防止任意字符串造成 WPF 转换错误。</summary>
    private static IReadOnlySet<string> Icons { get; } = QuickIconOption.Create().Select(item => item.Kind).ToHashSet();

    /// <summary>格式号，遇到较新格式拒绝覆盖。</summary>
    public int Schema { get; init; } = 1;

    /// <summary>完整命令顺序，分组显示时组内顺序不变。</summary>
    public IReadOnlyList<QuickCommand> Commands { get; init; } = [];

    /// <summary>仅记录最近使用的编号，不记录终端执行文本。</summary>
    public IReadOnlyList<Guid> Recent { get; init; } = [];

    /// <summary>固定侧栏后，再次进入命令台自动显示。</summary>
    public bool Pinned { get; init; }

    /// <summary>侧栏宽度，使用 WPF 设备无关单位。</summary>
    public double Width { get; init; } = 260;

    /// <summary>上次选择的全部、收藏或最近使用视图，不包含搜索词。</summary>
    public string Filter { get; init; } = "all";

    /// <summary>与本次命令快照中的分组名称对应的折叠项。</summary>
    public IReadOnlyList<string> Collapsed { get; init; } = [];

    /// <summary>内存中的演示或首次运行快照，不访问文件。</summary>
    /// <returns>使用当前界面语言的默认目录。</returns>
    internal static QuickCommandStore Defaults() => new() { Commands = QuickBuiltins.All.Values.ToArray() };

    /// <summary>从当前程序配置目录读入，调用方在工作线程执行。</summary>
    /// <returns>已校验的独立命令快照。</returns>
    internal static QuickCommandStore Load() => Load(storagePath);

    /// <summary>首次启动补入内置命令，不用默认数据覆写损坏的文件。</summary>
    /// <param name="path">本地存储文件或隔离测试路径。</param>
    /// <returns>语言已经同步的命令快照。</returns>
    internal static QuickCommandStore Load(string path)
    {
        try { return Read(path).Relocalize(); }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return Defaults(); }
    }

    /// <summary>按内置命令的稳定标识转换所属分组，保留折叠状态、自定义组名、收藏和排列。</summary>
    /// <returns>替换内置文本后的目录。</returns>
    internal QuickCommandStore Relocalize()
    {
        var collapsed = Collapsed.ToHashSet();
        var commands = Commands.Select(item => QuickBuiltins.Find(item) is { } known
            ? known with { Favorite = item.Favorite } : item).ToArray();
        return this with
        {
            Commands = commands,
            Collapsed = commands.Where((_, index) => collapsed.Contains(Commands[index].Group))
                .Select(item => item.Group).Distinct().ToArray()
        };
    }

    /// <summary>异步取值结束后重新核对命令。仅允许内置条目随语言切换更新展示文本。</summary>
    /// <param name="snapshot">开始取值时已在命令库中核对的条目。</param>
    /// <returns>仍与原操作一致的当前条目，已删除或修改时返回空。</returns>
    internal QuickCommand? ResolvePending(QuickCommand snapshot)
    {
        var current = Commands.FirstOrDefault(item => item.Id == snapshot.Id);
        if (current == null || current == snapshot)
            return current;
        return QuickBuiltins.Find(snapshot) is { } known && current == (known with { Favorite = snapshot.Favorite })
            ? current : null;
    }

    /// <summary>仅恢复内置条目，保留用户自定义命令。</summary>
    /// <returns>含内置命令和用户全部命令的新快照。</returns>
    internal QuickCommandStore Restore()
    {
        var favorites = Commands.Where(item => item.Favorite).Select(item => item.Id).ToHashSet();
        return this with
        {
            Commands = [.. QuickBuiltins.All.Values.Select(item => item with { Favorite = favorites.Contains(item.Id) }),
                        .. Commands.Where(item => !item.IsBuiltIn)]
        };
    }

    /// <summary>导入时重新编号，禁用批量并要求人工核对。不能导入内置信任和历史。</summary>
    /// <param name="path">显式选定的 JSON 文件。</param>
    /// <returns>仅供审核的命令，需再次确认后合并。</returns>
    internal static QuickCommand[] Import(string path) => Read(path, true).Commands.Select(item => item with
    {
        Id = Guid.NewGuid(), RequiresConfirmation = true, AllowBatch = false
    }).ToArray();

    /// <summary>在原目录追加审核后的条目，不覆盖已有同名命令。</summary>
    /// <param name="incoming">审核过的自定义命令。</param>
    /// <returns>同名重复项跳过后的目录。</returns>
    internal QuickCommandStore Merge(IEnumerable<QuickCommand> incoming)
    {
        var commands = Commands.ToList();
        var keys = commands.Select(c => (c.Group, c.Name, c.Command)).ToHashSet();
        foreach (var item in incoming)
            if (keys.Add((item.Group, item.Name, item.Command)))
                commands.Add(item);
        var merged = this with { Commands = commands.ToArray() };
        merged.Validate();
        return merged;
    }

    /// <summary>限制文件大小、对象深度和命令数量，禁止静默部分导入。</summary>
    /// <param name="path">源文件。</param>
    /// <param name="external">外部导入时允许相同编号，因为导入后会重新编号。</param>
    /// <returns>完整且格式合法的快照。</returns>
    private static QuickCommandStore Read(string path, bool external = false)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        if (stream.Length is <= 0 or > maximumBytes) throw Invalid();
        var data = JsonSerializer.Deserialize<QuickCommandStore>(stream, options) ?? throw Invalid();
        data.Validate(external);
        return data;
    }

    /// <summary>所有写入先验证完整快照。禁止向已占用的内置编号写入自定义脚本。</summary>
    /// <param name="external">是否来自外部导入路径。</param>
    internal void Validate(bool external = false)
    {
        if (Schema != 1 || Commands is not { Count: <= 512 } || Recent is not { Count: <= 12 } ||
            Filter is not ("all" or "favorites" or "recent") || Collapsed is not { Count: <= 512 } ||
            Collapsed.Any(group => !QuickTemplate.ValidText(group, 64)) ||
            !double.IsFinite(Width) || Width is < 220 or > 360)
            throw Invalid();
        HashSet<Guid> ids = [];
        foreach (var item in Commands)
        {
            if (item == null || !QuickTemplate.ValidText(item.Group, 64) || !QuickTemplate.ValidText(item.Name, 96) ||
                !Icons.Contains(item.Icon) || item.Description != "" && !QuickTemplate.ValidText(item.Description, 256))
                throw Invalid();
            QuickTemplate.Validate(item.Command);
            if (!external && (item.Id == Guid.Empty || !ids.Add(item.Id) || QuickBuiltins.All.ContainsKey(item.Id) && !item.IsBuiltIn))
                throw Invalid();
        }
    }

    /// <summary>生成不回显命令、文件或凭据的校验错误。</summary>
    /// <returns>适合展示的格式说明。</returns>
    private static InvalidDataException Invalid() => new(App.Translate("InvalidCommandLibraryLimit512Commands"));

    /// <summary>后台保存本地命令库，直到成功替换之前原文件保持不变。</summary>
    /// <param name="token">允许取消未提交的写入。</param>
    /// <returns>写入并完成替换的任务。</returns>
    internal Task SaveAsync(CancellationToken token) => WriteAsync(storagePath, token);

    /// <summary>只导出模板目录，不带使用记录或窗口偏好，不允许覆盖程序配置。</summary>
    /// <param name="path">用户确认的导出路径。</param>
    /// <param name="token">中止导出操作。</param>
    /// <returns>导出任务。</returns>
    internal Task ExportAsync(string path, CancellationToken token)
    {
        if (Path.GetFullPath(path).StartsWith(Path.GetFullPath(Config.Root) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException(App.Translate("ChooseLocationOutsideConfigurationDirectory"));
        return WriteAsync(path, token, templatesOnly: true);
    }

    /// <summary>临时文件和目标同目录，避免 UI 线程等待磁盘，失败时清理本次写入。</summary>
    /// <param name="path">目标文件路径。</param>
    /// <param name="token">临时文件提交前接受取消。</param>
    /// <param name="templatesOnly">外部交换文件只包含格式号和命令定义。</param>
    /// <returns>保存结果。</returns>
    internal async Task WriteAsync(string path, CancellationToken token, bool templatesOnly = false)
    {
        await Task.CompletedTask.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
        token.ThrowIfCancellationRequested();
        Validate();
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 16384, true))
            {
                if (templatesOnly)
                    await JsonSerializer.SerializeAsync(stream, new { Schema, Commands }, options, token).ConfigureAwait(false);
                else
                    await JsonSerializer.SerializeAsync(stream, this, options, token).ConfigureAwait(false);
                if (stream.Length > maximumBytes) throw Invalid();
            }
            token.ThrowIfCancellationRequested();
            File.Move(temporary, path, true);
        }
        finally { File.Delete(temporary); }
    }
}
