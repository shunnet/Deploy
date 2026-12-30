using System.Text.Json.Serialization;

namespace Snet.Deploy;

/// <summary>不包含服务器身份或展开结果的快捷命令定义。执行策略从程序内置表核对。</summary>
internal sealed record QuickCommand
{
    /// <summary>稳定编号，用于排序、收藏和最近使用记录。</summary>
    public Guid Id { get; init; } = Guid.NewGuid();

    /// <summary>用户可自定义的文件夹名称。</summary>
    public string Group { get; init; } = "";

    /// <summary>命令的展示名称。</summary>
    public string Name { get; init; } = "";

    /// <summary>允许的 Material Design 图标名。</summary>
    public string Icon { get; init; } = "Console";

    /// <summary>用途、前置条件或风险提示。</summary>
    public string Description { get; init; } = "";

    /// <summary>只允许单行命令模板，不落盘替换后的内容。</summary>
    public string Command { get; init; } = "";

    /// <summary>是否允许从批量运维中选择，导入时默认关闭。</summary>
    public bool AllowBatch { get; init; }

    /// <summary>使用 sudo 交互提示，绝不在命令中携带密码。</summary>
    public bool RequiresAdmin { get; init; }

    /// <summary>在终端明确发送时再次确认目标与命令。</summary>
    public bool RequiresConfirmation { get; init; } = true;

    /// <summary>是否显示在收藏筛选中。</summary>
    public bool Favorite { get; init; }

    /// <summary>程序内置的原始定义，不依据文件提供的标志赋予信任。</summary>
    [JsonIgnore] public bool IsBuiltIn => QuickBuiltins.Find(this) != null;

    /// <summary>只有未修改的、无特权、无需确认的内置查询可以直接双击。</summary>
    [JsonIgnore] public bool IsTrustedReadOnly => IsBuiltIn && !RequiresAdmin && !RequiresConfirmation;

    /// <summary>是否需要指定当前服务器上的部署包。</summary>
    [JsonIgnore] public bool RequiresPackage => QuickTemplate.PackageVariables.Any(key => Command.Contains("{{" + key + "}}", StringComparison.Ordinal));

    /// <summary>展开前是否需要单独核对当前发布版本。</summary>
    [JsonIgnore] public bool RequiresVersion => Command.Contains("{{Version}}", StringComparison.Ordinal);

    /// <summary>识别需要复用现有受保护管理通道的服务操作。</summary>
    [JsonIgnore] internal string ServiceAction => IsBuiltIn && RequiresAdmin && Command.StartsWith("systemctl ", StringComparison.Ordinal)
        ? Command.Split(' ')[1] : "";

    /// <summary>悬浮提示不包含真实服务器信息。</summary>
    [JsonIgnore] public string Hint => (Description.Length == 0 ? "" : Description + "\n") + Command + "\n" +
        (IsTrustedReadOnly ? Translate("单击填入 · 双击运行", "Click to fill · Double-click to run")
                           : Translate("单击填入 · 核对后发送", "Click to fill · Review before sending"));

    /// <summary>选择控件中显示的文件夹和名称。</summary>
    /// <returns>便于区分同名命令的显示文本。</returns>
    public override string ToString() => $"{Group} / {Name}";
}
