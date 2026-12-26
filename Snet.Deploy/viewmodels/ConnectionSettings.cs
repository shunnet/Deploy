using Snet.Windows.Controls.property.core.DataAnnotations;

namespace Snet.Deploy;

/// <summary>服务器连接及服务属性，修改只作用于编辑副本。</summary>
internal sealed class ConnectionSettings : BindNotify
{
    /// <summary>载入服务器快照，面板编辑不会修改原记录。</summary>
    public ConnectionSettings(Target draft)
    {
        Name = draft.Name;
        Project = draft.Project;
        Host = draft.Host;
        Port = draft.Port;
        User = draft.User;
        Key = draft.Key;
        Secret = draft.Secret;
        SudoPassword = draft.SudoPassword;
    }

    /// <summary>将当前属性合并到新记录，供预览和校验使用。</summary>
    public Target Apply(Target source) => source with
    {
        Name = Name,
        Project = Project,
        Host = Host,
        Port = Port,
        User = User,
        Key = Key,
        Secret = Secret,
        SudoPassword = SudoPassword,
    };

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

    /// <summary>SSH 端口。</summary>
    [Description("SSH 端口"), DisplayName("SSH port")]
    public int Port
    {
        get => GetProperty(() => Port);
        set => SetProperty(() => Port, value);
    }

    /// <summary>部署用户。</summary>
    [Description("部署用户"), DisplayName("Deploy user")]
    public string User
    {
        get => GetProperty(() => User) ?? "";
        set => SetProperty(() => User, value ?? "");
    }

    /// <summary>SSH 私钥文件。</summary>
    [Description("SSH 私钥文件"), DisplayName("Private key")]
    [InputFilePath("", "SSH|*.*")]
    public string Key
    {
        get => GetProperty(() => Key) ?? "";
        set => SetProperty(() => Key, value ?? "");
    }

    /// <summary>SSH 密码或私钥口令。</summary>
    [Description("SSH 密码或私钥口令"), DisplayName("SSH password / passphrase")]
    public string Secret
    {
        get => GetProperty(() => Secret) ?? "";
        set => SetProperty(() => Secret, value ?? "");
    }

    /// <summary>sudo 密码。</summary>
    [Description("sudo 密码"), DisplayName("sudo password")]
    public string SudoPassword
    {
        get => GetProperty(() => SudoPassword) ?? "";
        set => SetProperty(() => SudoPassword, value ?? "");
    }
}
