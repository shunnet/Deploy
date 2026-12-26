using Snet.Windows.Controls.property.core.DataAnnotations;

namespace Snet.Deploy;

/// <summary>服务器连接及服务属性，修改只作用于编辑副本。</summary>
internal sealed class ConnectionSettings : BindNotify
{
    /// <summary>载入服务器快照，面板编辑不会修改原记录。</summary>
    /// <param name="draft">已隔离复制操作的身份和登录配置。</param>
    public ConnectionSettings(Target draft)
    {
        Name = draft.Name;
        Project = draft.Project;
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

    /// <summary>将当前属性合并到新记录，供预览和校验使用。</summary>
    /// <param name="source">接收连接设置的副本。</param>
    /// <returns>只携带所选认证方式对应凭据的副本。</returns>
    public Target Apply(Target source)
    {
        if (!int.TryParse(PortText.Trim(), out int port) || port is < 1 or > 65535)
            throw new InvalidDataException(Translate("SSH 端口必须为 1 至 65535 的整数", "SSH port must be an integer between 1 and 65535"));
        string key = UsePrivateKey ? Key.Trim() : "";
        if (UsePrivateKey && !SourceInfo.IsLocalPath(key))
            throw new InvalidDataException(Translate("请选择本机 SSH 私钥文件", "Choose a local SSH private key file"));
        return source with
        {
            Name = Name.Trim(),
            Project = Project.Trim(),
            Host = Host.Trim(),
            Port = port,
            User = User.Trim(),
            Key = key,
            Secret = UsePrivateKey ? Passphrase : Secret,
            SudoPassword = SudoPassword
        };
    }

    /// <summary>服务器名称。</summary>
    [Description("服务器名称"), DisplayName("Server name")]
    public string Name
    {
        get => GetProperty(() => Name) ?? "";
        set => SetProperty(() => Name, value ?? "");
    }

    /// <summary>所属项目。</summary>
    [Description("所属项目"), DisplayName("Project")]
    public string Project
    {
        get => GetProperty(() => Project) ?? "";
        set => SetProperty(() => Project, value ?? "");
    }

    /// <summary>SSH 主机。</summary>
    [Description("SSH 主机"), DisplayName("SSH host")]
    public string Host
    {
        get => GetProperty(() => Host) ?? "";
        set => SetProperty(() => Host, value ?? "");
    }

    /// <summary>保留输入原文，提交时统一验证，避免类型转换失败后沿用旧端口。</summary>
    [Description("SSH 端口"), DisplayName("SSH port")]
    public string PortText
    {
        get => GetProperty(() => PortText) ?? "";
        set => SetProperty(() => PortText, value ?? "");
    }

    /// <summary>部署用户。</summary>
    [Description("部署用户"), DisplayName("Deploy user")]
    public string User
    {
        get => GetProperty(() => User) ?? "";
        set => SetProperty(() => User, value ?? "");
    }

    /// <summary>明确选择密码或私钥登录，切换时不混用两种凭据。</summary>
    [Description("使用 SSH 私钥"), DisplayName("Use SSH key")]
    public bool UsePrivateKey
    {
        get => GetProperty(() => UsePrivateKey);
        set => SetProperty(() => UsePrivateKey, value);
    }

    /// <summary>仅供密码认证使用的 SSH 登录密码。</summary>
    [Description("SSH 密码"), DisplayName("SSH password")]
    [VisibleBy(nameof(UsePrivateKey), false)]
    public string Secret
    {
        get => GetProperty(() => Secret) ?? "";
        set => SetProperty(() => Secret, value ?? "");
    }

    /// <summary>仅供密钥认证使用的本机 SSH 私钥文件。</summary>
    [Description("SSH 私钥文件"), DisplayName("Private key")]
    [VisibleBy(nameof(UsePrivateKey))]
    [InputFilePath("", "SSH|*.*")]
    public string Key
    {
        get => GetProperty(() => Key) ?? "";
        set => SetProperty(() => Key, value ?? "");
    }

    /// <summary>可选私钥口令，切换回密码登录时不会发送到服务器。</summary>
    [Description("SSH 私钥口令"), DisplayName("Key passphrase")]
    [VisibleBy(nameof(UsePrivateKey))]
    public string Passphrase
    {
        get => GetProperty(() => Passphrase) ?? "";
        set => SetProperty(() => Passphrase, value ?? "");
    }

    /// <summary>sudo 密码。</summary>
    [Description("sudo 密码"), DisplayName("sudo password")]
    public string SudoPassword
    {
        get => GetProperty(() => SudoPassword) ?? "";
        set => SetProperty(() => SudoPassword, value ?? "");
    }
}
