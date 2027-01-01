using Snet.Windows.Controls.property.core.DataAnnotations;

namespace Snet.Deploy;

/// <summary>服务器连接及服务属性，修改只作用于编辑副本。</summary>
internal sealed class ConnectionSettings : BindNotify
{
    readonly Dictionary<string, string[]> groups;
    readonly Dictionary<string, string> groupDrafts = new(StringComparer.Ordinal);

    /// <summary>载入服务器快照，面板编辑不会修改原记录。</summary>
    /// <param name="draft">已隔离复制操作的身份和登录配置。</param>
    /// <param name="locations">项目及分组来源，在打开编辑器时建立独立的候选索引。</param>
    public ConnectionSettings(Target draft, IEnumerable<ServerGroupPath>? locations = null)
    {
        groups = (locations ?? []).Append(new ServerGroupPath(draft.Project, draft.GroupPath))
            .Where(item => !string.IsNullOrWhiteSpace(item.Project))
            .GroupBy(item => item.Project, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.SelectMany(item => Paths(item.Path))
                .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray(), StringComparer.Ordinal);
        Projects = groups.Keys.Order(StringComparer.Ordinal).ToArray();
        Name = draft.Name;
        Project = draft.Project;
        GroupPath = draft.GroupPath;
        Tags = string.Join(", ", draft.Tags);
        Host = draft.Host;
        PortText = draft.Port.ToString();
        User = draft.User;
        UsePrivateKey = draft.Key.Length > 0;
        Key = draft.Key;
        if (UsePrivateKey)
            Passphrase = draft.Secret;
        else
            Secret = draft.Secret;
        SudoPassword = draft.SudoPassword;
    }

    /// <summary>包含所有父级，即使只有最末一级关联了服务器。</summary>
    /// <param name="path">已规范化的分组路径，空串表示未分组。</param>
    /// <returns>从最深一级到项目根下的首级分组。</returns>
    static IEnumerable<string> Paths(string path)
    {
        while (path.Length > 0)
        {
            yield return path;
            int slash = path.LastIndexOf('/');
            if (slash < 0)
                break;
            path = path[..slash];
        }
    }

    /// <summary>所有已登记的项目名称，不包含项目范围筛选器的虚拟选项。</summary>
    [System.ComponentModel.Browsable(false)]
    public string[] Projects { get; }

    /// <summary>当前项目的分组候选。无匹配时仍允许手动输入。</summary>
    [System.ComponentModel.Browsable(false)]
    public string[] GroupPaths => groups.GetValueOrDefault(Project.Trim()) ?? [];

    /// <summary>将当前属性合并到新记录，供预览和校验使用。</summary>
    /// <param name="source">接收连接设置的副本。</param>
    /// <returns>只携带所选认证方式对应凭据的副本。</returns>
    public Target Apply(Target source)
    {
        if (!int.TryParse(PortText.Trim(), out int port) || port is < 1 or > 65535)
            throw new InvalidDataException(App.Translate("SSHPortMustIntegerBetween1"));
        string key = UsePrivateKey ? Key.Trim() : "";
        if (UsePrivateKey && !SourceInfo.IsLocalPath(key))
            throw new InvalidDataException(App.Translate("ChooseLocalSSHPrivateKeyFile"));
        return source with
        {
            Name = Name.Trim(),
            Project = Project.Trim(),
            GroupPath = ServerGroups.Normalize(GroupPath),
            Tags = ServerGroups.ParseTags(Tags),
            Host = Host.Trim(),
            Port = port,
            User = User.Trim(),
            Key = key,
            Secret = UsePrivateKey ? Passphrase : Secret,
            SudoPassword = SudoPassword
        };
    }

    /// <summary>服务器名称。</summary>
    [Description("PropertyServerName"), DisplayName("PropertyServerName")]
    public string Name
    {
        get => GetProperty(() => Name) ?? "";
        set => SetProperty(() => Name, value ?? "");
    }

    /// <summary>所属项目。</summary>
    [Description("PropertyProject"), DisplayName("PropertyProject")]
    [ItemsSourceProperty(nameof(Projects)), Editable(true)]
    public string Project
    {
        get => GetProperty(() => Project) ?? "";
        set
        {
            string previous = Project.Trim();
            SetProperty(() => Project, value ?? "");
            string current = Project.Trim();
            if (previous == current)
                return;
            // 保存每个项目在本次编辑中的草稿，切换时不会误把旧组建到新项目下。
            if (GroupPath.Length == 0)
                groupDrafts.Remove(previous);
            else
                groupDrafts[previous] = GroupPath;
            OnPropertyChanged(nameof(GroupPaths));
            GroupPath = groupDrafts.GetValueOrDefault(current, "");
        }
    }

    /// <summary>支持按斜杠划分子组，留空将归入未分组。</summary>
    [Description("PropertyGroupPath"), DisplayName("PropertyGroupPath")]
    [ItemsSourceProperty(nameof(GroupPaths)), Editable(true)]
    public string GroupPath
    {
        get => GetProperty(() => GroupPath) ?? "";
        set => SetProperty(() => GroupPath, value ?? "");
    }

    /// <summary>使用中英文逗号分隔自定义标签。</summary>
    [Description("PropertyTags"), DisplayName("PropertyTags")]
    public string Tags
    {
        get => GetProperty(() => Tags) ?? "";
        set => SetProperty(() => Tags, value ?? "");
    }

    /// <summary>SSH 主机。</summary>
    [Description("PropertySshHost"), DisplayName("PropertySshHost")]
    public string Host
    {
        get => GetProperty(() => Host) ?? "";
        set => SetProperty(() => Host, value ?? "");
    }

    /// <summary>保留输入原文，提交时统一验证，避免类型转换失败后沿用旧端口。</summary>
    [Description("PropertySshPort"), DisplayName("PropertySshPort")]
    public string PortText
    {
        get => GetProperty(() => PortText) ?? "";
        set => SetProperty(() => PortText, value ?? "");
    }

    /// <summary>部署用户。</summary>
    [Description("PropertyDeployUser"), DisplayName("PropertyDeployUser")]
    public string User
    {
        get => GetProperty(() => User) ?? "";
        set => SetProperty(() => User, value ?? "");
    }

    /// <summary>明确选择密码或私钥登录，切换时不混用两种凭据。</summary>
    [Description("PropertyUseSshKey"), DisplayName("PropertyUseSshKey")]
    public bool UsePrivateKey
    {
        get => GetProperty(() => UsePrivateKey);
        set => SetProperty(() => UsePrivateKey, value);
    }

    /// <summary>仅供密码认证使用的 SSH 登录密码。</summary>
    [Description("PropertySshPassword"), DisplayName("PropertySshPassword")]
    [VisibleBy(nameof(UsePrivateKey), false)]
    public string Secret
    {
        get => GetProperty(() => Secret) ?? "";
        set => SetProperty(() => Secret, value ?? "");
    }

    /// <summary>仅供密钥认证使用的本机 SSH 私钥文件。</summary>
    [Description("PropertyPrivateKey"), DisplayName("PropertyPrivateKey")]
    [VisibleBy(nameof(UsePrivateKey))]
    [InputFilePath("", "SSH|*.*")]
    public string Key
    {
        get => GetProperty(() => Key) ?? "";
        set => SetProperty(() => Key, value ?? "");
    }

    /// <summary>可选私钥口令，切换回密码登录时不会发送到服务器。</summary>
    [Description("PropertyPassphrase"), DisplayName("PropertyPassphrase")]
    [VisibleBy(nameof(UsePrivateKey))]
    public string Passphrase
    {
        get => GetProperty(() => Passphrase) ?? "";
        set => SetProperty(() => Passphrase, value ?? "");
    }

    /// <summary>sudo 密码。</summary>
    [Description("PropertySudoPassword"), DisplayName("PropertySudoPassword")]
    public string SudoPassword
    {
        get => GetProperty(() => SudoPassword) ?? "";
        set => SetProperty(() => SudoPassword, value ?? "");
    }
}
