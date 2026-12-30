namespace Snet.Deploy;

/// <summary>模态编辑采用独立副本。导入模式只展示待添加的模板，无执行入口。</summary>
internal sealed class QuickEditorViewModel : BindNotify
{
    private readonly QuickCommand original = new();
    private readonly IReadOnlyList<QuickCommand> library = [];
    private readonly Target? target;
    private readonly string packageName = "";

    /// <summary>填入新建、复制或编辑草稿。</summary>
    /// <param name="command">要编辑的定义。</param>
    /// <param name="commands">分组候选及同名检查来源。</param>
    /// <param name="current">提供单机生效值的当前服务器。</param>
    /// <param name="packageName">当前关联包名。</param>
    internal QuickEditorViewModel(QuickCommand command, IReadOnlyList<QuickCommand> commands, Target? current, string packageName)
    {
        original = command;
        library = commands;
        target = current;
        this.packageName = packageName;
        Groups = commands.Select(c => c.Group).Append(command.Group).Distinct().ToArray();
        Group = command.Group;
        Name = command.Name;
        Icon = Icons.First(option => option.Kind == command.Icon);
        Description = command.Description;
        Command = command.Command;
        RequiresAdmin = command.RequiresAdmin;
        RequiresConfirmation = command.RequiresConfirmation || command.RequiresAdmin;
        AllowBatch = command.AllowBatch;
        Favorite = command.Favorite;
    }

    /// <summary>导入模式下不创建任何终端连接。</summary>
    /// <param name="incoming">待确认的命令清单。</param>
    internal QuickEditorViewModel(QuickCommand[] incoming) => Incoming = incoming;

    /// <summary>审核列表。</summary>
    public QuickCommand[] Incoming { get; } = [];

    /// <summary>是否为导入审阅。</summary>
    public bool Review => Incoming.Length > 0;

    /// <summary>窗口标题。</summary>
    public string Title => Review ? Translate($"审核导入 · {Incoming.Length} 条", $"Review import · {Incoming.Length}")
        : Translate("快捷命令编辑器", "Quick command editor");

    /// <summary>可复用的文件夹名称。</summary>
    public string[] Groups { get; } = [];

    /// <summary>图标白名单。</summary>
    public QuickIconOption[] Icons { get; } = QuickIconOption.Create();

    /// <summary>可在光标位置插入的变量。</summary>
    public IReadOnlyList<string> Variables => QuickTemplate.Variables;

    /// <summary>已有分组候选。</summary>
    public string? ExistingGroup
    {
        get => GetProperty(() => ExistingGroup);
        set { if (SetProperty(() => ExistingGroup, value) && value != null) Group = value; }
    }

    /// <summary>自由填写的文件夹。</summary>
    public string Group
    {
        get => GetProperty(() => Group) ?? "";
        set
        {
            if (SetProperty(() => Group, value) && ExistingGroup != null && ExistingGroup != value)
                ExistingGroup = null;
        }
    }

    /// <summary>命令名称。</summary>
    public string Name
    {
        get => GetProperty(() => Name) ?? "";
        set => SetProperty(() => Name, value);
    }

    /// <summary>显示图标。</summary>
    public QuickIconOption Icon
    {
        get => GetProperty(() => Icon) ?? Icons[0];
        set => SetProperty(() => Icon, value);
    }

    /// <summary>单行用途说明。</summary>
    public string Description
    {
        get => GetProperty(() => Description) ?? "";
        set => SetProperty(() => Description, value);
    }

    /// <summary>源模板，用户可直接粘贴。</summary>
    public string Command
    {
        get => GetProperty(() => Command) ?? "";
        set { if (SetProperty(() => Command, value)) OnPropertyChanged(nameof(Preview)); }
    }

    /// <summary>当前选择的变量名称。</summary>
    public string Variable
    {
        get => GetProperty(() => Variable) ?? "ServiceUnit";
        set => SetProperty(() => Variable, value);
    }

    /// <summary>以管理员运行时强制二次确认。</summary>
    public bool RequiresAdmin
    {
        get => GetProperty(() => RequiresAdmin);
        set
        {
            if (SetProperty(() => RequiresAdmin, value))
            {
                if (value) RequiresConfirmation = true;
                OnPropertyChanged(nameof(Preview));
            }
        }
    }

    /// <summary>显式发送时弹出确认。</summary>
    public bool RequiresConfirmation
    {
        get => GetProperty(() => RequiresConfirmation);
        set => SetProperty(() => RequiresConfirmation, value || RequiresAdmin);
    }

    /// <summary>允许出现在批量运维中，实际执行仍需人工确认。</summary>
    public bool AllowBatch { get; set; }

    /// <summary>是否收藏。</summary>
    public bool Favorite { get; set; }

    /// <summary>当前上下文只读预览，版本变量仅在真实填入时读取。</summary>
    public string Preview
    {
        get
        {
            if (Command.Length == 0) return Translate("输入模板后显示预览。", "Enter a command to preview it.");
            if (target == null) return Translate("选择服务器后可预览。", "Select a server to preview.");
            try
            {
                var item = Draft();
                var value = QuickTemplate.TerminalLine(item, target, packageName, "VERSION");
                return item.RequiresVersion ? value + "\n" + Translate("VERSION 将在填入时读取。", "VERSION will be read when filling the command.") : value;
            }
            catch (InvalidDataException error) { return error.Message; }
        }
    }

    /// <summary>窗口底部的常驻说明或校验提示。</summary>
    public string Note
    {
        get => GetProperty(() => Note) ?? (Review
            ? Translate("仅添加模板，跳过重复项。导入后关闭批量并启用执行确认。", "Templates only. Skip duplicates. Confirmation on, batch off.")
            : Translate("单行命令，变量放在引号外。请勿保存密码或令牌。", "One line. Keep variables outside quotes. Never save passwords or tokens."));
        private set => SetProperty(() => Note, value);
    }

    /// <summary>确认成功后的完整命令，取消不生成结果。</summary>
    public QuickCommand? Result { get; private set; }

    /// <summary>拼接当前编辑值，不更改原始命令。</summary>
    /// <returns>临时定义。</returns>
    private QuickCommand Draft() => original with
    {
        Group = Group.Trim(), Name = Name.Trim(), Icon = Icon.Kind, Description = Description.Trim(), Command = Command,
        Favorite = Favorite, RequiresAdmin = RequiresAdmin, RequiresConfirmation = RequiresConfirmation || RequiresAdmin,
        AllowBatch = AllowBatch
    };

    /// <summary>拒绝重复名称、非法占位符、控制字符和已知凭据，保留草稿供修正。</summary>
    /// <returns>是否允许确认退出。</returns>
    internal bool Accept()
    {
        if (Review) return true;
        try
        {
            var item = Draft();
            if (item.Group.Length == 0 || item.Name.Length == 0)
                throw new InvalidDataException(Translate("请输入分组和名称。", "Enter a group and name."));
            if (library.Any(other => other.Id != item.Id && other.Group == item.Group && other.Name == item.Name))
                throw new InvalidDataException(Translate("同一分组已存在这个名称。", "The group already has this command name."));
            if (target != null && new[] { target.Secret, target.SudoPassword }.Any(secret => secret.Length > 0 &&
                new[] { item.Name, item.Group, item.Description, item.Command }.Any(value => value.Trim() == secret ||
                    secret.Length >= 4 && value.Contains(secret, StringComparison.Ordinal))))
                throw new InvalidDataException(Translate("请勿在快捷命令中保存凭据。", "Do not store credentials in commands."));
            new QuickCommandStore { Commands = [item] }.Validate();
            Result = item;
            return true;
        }
        catch (InvalidDataException error)
        {
            Note = error.Message;
            return false;
        }
    }
}
