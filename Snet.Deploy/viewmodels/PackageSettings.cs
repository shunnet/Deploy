using Snet.Windows.Controls.property.core.DataAnnotations;

namespace Snet.Deploy;

/// <summary>部署包的发布来源、服务身份和监听参数。</summary>
internal sealed class PackageSettings : BindNotify
{
    readonly PublishSettings publish;

    /// <summary>载入发布目标，不复制 SSH 数据。</summary>
    /// <param name="draft">正在编辑的发布配置。</param>
    /// <param name="publish">同一编辑会话的发布参数。</param>
    public PackageSettings(Target draft, PublishSettings publish)
    {
        this.publish = publish;
        Name = draft.Name;
        Service = draft.Service;
        Folder = draft.Folder;
    }

    /// <summary>以占位账户验证包，部署时由实际服务器提供账户。</summary>
    /// <param name="source">已有的启动设置。</param>
    /// <returns>附带部署包标识、目录与服务名的草稿副本。</returns>
    public Target Apply(Target source) => source with
    {
        Name = Name, Folder = Folder, Service = Service, Host = "localhost", Project = "Package"
    };

    /// <summary>需要在本地验证的项目或已发布 ZIP 路径。</summary>
    [Description("PropertySource"), DisplayName("PropertySource")]
    [InputFilePath("csproj", ".NET / ZIP|*.csproj;*.zip")]
    public string Source
    {
        get => publish.Source;
        set
        {
            publish.Source = value;
            OnPropertyChanged(nameof(Source));
        }
    }

    /// <summary>部署包名称。</summary>
    [Description("PropertyPackageName"), DisplayName("PropertyPackageName")]
    public string Name
    {
        get => GetProperty(() => Name) ?? "";
        set => SetProperty(() => Name, value ?? "");
    }

    /// <summary>Ubuntu 目录。</summary>
    [Description("PropertyUbuntuDirectory"), DisplayName("PropertyUbuntuDirectory")]
    public string Folder
    {
        get => GetProperty(() => Folder) ?? "";
        set => SetProperty(() => Folder, value ?? "");
    }

    /// <summary>服务名。</summary>
    [Description("PropertyServiceName"), DisplayName("PropertyServiceName")]
    public string Service
    {
        get => GetProperty(() => Service) ?? "";
        set => SetProperty(() => Service, value ?? "");
    }

    /// <summary>启动 IP。</summary>
    [Description("PropertyListenIp"), DisplayName("PropertyListenIp")]
    public string StartIp
    {
        get => GetProperty(() => StartIp) ?? "";
        set => SetProperty(() => StartIp, value ?? "");
    }

    /// <summary>启动端口。</summary>
    [Description("PropertyListenPort"), DisplayName("PropertyListenPort")]
    public string StartPort
    {
        get => GetProperty(() => StartPort) ?? "";
        set => SetProperty(() => StartPort, value ?? "");
    }

}
