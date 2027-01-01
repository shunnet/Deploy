using Snet.Windows.Controls.property.core.DataAnnotations;

namespace Snet.Deploy;

/// <summary>构建参数及启动配置，修改只作用于编辑副本。</summary>
internal sealed class PublishSettings : BindNotify
{
    /// <summary>载入服务器快照，面板编辑不会修改原记录。</summary>
    /// <param name="draft">部署包的初始设置。</param>
    public PublishSettings(Target draft)
    {
        UserService = draft.UserService;
        Enable = draft.Enable;
        Source = draft.Source;
        Entry = draft.Entry;
        Net = draft.Net;
        Arch = draft.Arch;
        ReleaseVersion = draft.ReleaseVersion;
        Arguments = draft.Arguments;
        HealthUrl = draft.HealthUrl;
        RestartOnFailure = draft.RestartOnFailure;
        AlwaysRestart = draft.RestartOnFailure && draft.AlwaysRestart;
        PreserveProduction = draft.PreserveProduction;
        EnvironmentText = ServiceUnit.EnvironmentText(draft);
    }

    /// <summary>将当前属性合并到新记录，供预览和校验使用。</summary>
    /// <param name="source">包含服务目录等基础字段的草稿。</param>
    /// <returns>组合了发布内容与启动参数的副本。</returns>
    public Target Apply(Target source) => ServiceUnit.ApplyEnvironment(source with
    {
        UserService = UserService,
        Enable = Enable,
        Source = Source,
        Entry = Entry,
        Net = Net,
        Arch = Arch,
        ReleaseVersion = ReleaseVersion,
        Arguments = Arguments,
        HealthUrl = HealthUrl,
        RestartOnFailure = RestartOnFailure,
        PreserveProduction = PreserveProduction,
        AlwaysRestart = AlwaysRestart,
    }, EnvironmentText);

    /// <summary>项目或 ZIP。</summary>
    [System.ComponentModel.Browsable(false)]
    public string Source
    {
        get => GetProperty(() => Source) ?? "";
        set => SetProperty(() => Source, value ?? "");
    }

    /// <summary>入口 DLL。</summary>
    [System.ComponentModel.Browsable(false)]
    [Description("PropertyEntryDll"), DisplayName("PropertyEntryDll")]
    public string Entry
    {
        get => GetProperty(() => Entry) ?? "";
        set => SetProperty(() => Entry, value ?? "");
    }

    /// <summary>允许选择的主版本，与目标配置验证的范围一致。</summary>
    [System.ComponentModel.Browsable(false)]
    public string[] NetVersions { get; } = Enumerable.Range(6, 25).Select(number => number.ToString()).ToArray();

    /// <summary>绑定字符串以保留空值或非法输入，避免 WPF 转换失败后沿用上次版本。</summary>
    [System.ComponentModel.Browsable(false)]
    public string NetText
    {
        get => GetProperty(() => NetText) ?? "";
        set => SetProperty(() => NetText, value ?? "");
    }

    /// <summary>.NET 主版本。无效时保持未选择状态，由保存校验明确提示。</summary>
    [System.ComponentModel.Browsable(false)]
    public int Net
    {
        get => int.TryParse(NetText, out int number) ? number : 0;
        set => NetText = value.ToString();
    }

    /// <summary>运行架构。</summary>
    [System.ComponentModel.Browsable(false)]
    [Description("PropertyArchitecture"), DisplayName("PropertyArchitecture")]
    [ItemsSourceProperty(nameof(Architectures))]
    public string Arch
    {
        get => GetProperty(() => Arch) ?? "";
        set => SetProperty(() => Arch, value ?? "");
    }

    /// <summary>发布版本（空为自动）。</summary>
    [System.ComponentModel.Browsable(false)]
    [Description("PropertyReleaseVersion"), DisplayName("PropertyReleaseVersion")]
    public string ReleaseVersion
    {
        get => GetProperty(() => ReleaseVersion) ?? "";
        set => SetProperty(() => ReleaseVersion, value ?? "");
    }

    /// <summary>用户级服务。</summary>
    [Description("PropertyUserService"), DisplayName("PropertyUserService")]
    public bool UserService
    {
        get => GetProperty(() => UserService);
        set => SetProperty(() => UserService, value);
    }

    /// <summary>随系统或会话启动。</summary>
    [Description("PropertyEnableAtBoot"), DisplayName("PropertyEnableAtBoot")]
    public bool Enable
    {
        get => GetProperty(() => Enable);
        set => SetProperty(() => Enable, value);
    }

    /// <summary>启动参数。</summary>
    [System.ComponentModel.Browsable(false)]
    [Description("PropertyArguments"), DisplayName("PropertyArguments")]
    public string Arguments
    {
        get => GetProperty(() => Arguments) ?? "";
        set => SetProperty(() => Arguments, value ?? "");
    }

    /// <summary>健康检查地址。</summary>
    [System.ComponentModel.Browsable(false)]
    public string HealthUrl
    {
        get => GetProperty(() => HealthUrl) ?? "";
        set => SetProperty(() => HealthUrl, value ?? "");
    }

    /// <summary>关闭异常重启时同时关闭始终重启。</summary>
    [Description("PropertyRestartOnFailure"), DisplayName("PropertyRestartOnFailure")]
    public bool RestartOnFailure
    {
        get => GetProperty(() => RestartOnFailure);
        set
        {
            SetProperty(() => RestartOnFailure, value);
            if (!value && AlwaysRestart)
                AlwaysRestart = false;
        }
    }

    /// <summary>正常退出时也重启，开启时自动包含异常重启。</summary>
    [Description("PropertyRestartOnSuccess"), DisplayName("PropertyRestartOnSuccess")]
    public bool AlwaysRestart
    {
        get => GetProperty(() => AlwaysRestart);
        set
        {
            SetProperty(() => AlwaysRestart, value);
            if (value && !RestartOnFailure)
                RestartOnFailure = true;
        }
    }

    /// <summary>同名时优先服务器的 appsettings.Production.json。包外文件始终保留。</summary>
    [Description("PropertyPreserveProduction"), DisplayName("PropertyPreserveProduction")]
    public bool PreserveProduction
    {
        get => GetProperty(() => PreserveProduction);
        set => SetProperty(() => PreserveProduction, value);
    }

    /// <summary>集中编辑所有启动环境变量，包括监听地址。</summary>
    [System.ComponentModel.Browsable(false)]
    public string EnvironmentText
    {
        get => GetProperty(() => EnvironmentText) ?? "";
        set => SetProperty(() => EnvironmentText, value ?? "");
    }

    /// <summary>允许选择的 Linux 处理器架构。</summary>
    [System.ComponentModel.Browsable(false)]
    public string[] Architectures { get; } = ["x64", "arm64"];
}
