namespace Snet.Deploy;

/// <summary>单个可选部署包，编辑对话框中的选择不直接修改原服务器。</summary>
internal sealed class PackageChoice : BindNotify
{
    /// <summary>初始化包引用和勾选状态。</summary>
    /// <param name="package">可复用部署包。</param>
    /// <param name="selected">是否已与当前服务器关联。</param>
    public PackageChoice(PackageProfile package, bool selected)
    {
        Package = package;
        EffectivePackage = package;
        Selected = selected;
    }

    /// <summary>共享包的只读快照。</summary>
    public PackageProfile Package { get; }

    /// <summary>与工作台行尾菜单双向同步，点击菜单外部时也会复位。</summary>
    public bool MenuOpen
    {
        get => GetProperty(() => MenuOpen);
        set => SetProperty(() => MenuOpen, value);
    }

    PackageOverride? custom;

    /// <summary>当前服务器上此包的独立覆盖快照。更换服务器时同步清除前一台的显示值。</summary>
    public PackageOverride? Override
    {
        get => custom;
        set
        {
            if (value is { IsEmpty: true })
                value = null;
            if (custom == value)
                return;
            EffectivePackage = value == null ? Package : Package with { Settings = value.Apply(Package.Settings) };
            custom = value;
            OnPropertyChanged(nameof(Override));
            OnPropertyChanged(nameof(HasOverride));
            OnPropertyChanged(nameof(EffectivePackage));
        }
    }

    /// <summary>标识此关联有独立启动设置，即使当前值恰好与默认相同也保留标记。</summary>
    public bool HasOverride => custom != null;

    /// <summary>列表、搜索与浏览器使用的生效副本。编辑共享设置始终使用原始 Package。</summary>
    public PackageProfile EffectivePackage { get; private set; }

    /// <summary>本机来源最近一次检查的异常原因，空值表示没有发现问题。该状态不参与配置保存。</summary>
    public string SourceProblem
    {
        get => GetProperty(() => SourceProblem) ?? "";
        set
        {
            if (SourceProblem == value)
                return;
            SetProperty(() => SourceProblem, value);
            OnPropertyChanged(nameof(HasSourceProblem));
            OnPropertyChanged(nameof(SourceProblemTip));
        }
    }

    /// <summary>是否需要显示重新定位本机文件的警告入口。</summary>
    public bool HasSourceProblem => SourceProblem.Length > 0;

    /// <summary>完整展示原因及原始路径，让用户明确正在修改哪个共享部署包。</summary>
    public string SourceProblemTip => HasSourceProblem
        ? SourceProblem + Environment.NewLine + Package.Settings.Source + Environment.NewLine +
          Translate("点击重新定位项目或 ZIP，保留配置和服务器关联。", "Click to locate the project or ZIP. Settings and server links are kept.")
        : "";

    /// <summary>当前服务器上该包的浏览器地址，未关联或未配置时为空。</summary>
    public Uri? VisitAddress { get; private set; }

    /// <summary>鼠标悬停时显示实际访问地址或无法访问的原因。</summary>
    public string VisitHint => VisitAddress != null
        ? Translate("在浏览器中访问", "Open in browser") + " · " + VisitAddress.AbsoluteUri
        : Translate("请检查服务器地址和部署包的监听端口", "Check the server address and package listening port");

    /// <summary>切换服务器、更新配置或切换语言时同步访问地址及提示。</summary>
    /// <param name="host">当前服务器的地址，未选择服务器时为空。</param>
    internal void RefreshVisitAddress(string? host)
    {
        VisitAddress = Selected ? EffectivePackage.GetVisitAddress(host) : null;
        OnPropertyChanged(nameof(VisitHint));
    }

    /// <summary>后台识别成功时展示实际版本，其余情况按当前语言实时取得手动值或默认标签。</summary>
    public string Version
    {
        get => GetProperty(() => Version) is { Length: > 0 } version ? version : Package.Version;
        set => SetProperty(() => Version, value);
    }

    /// <summary>切换语言时只刷新自动标签，不覆盖后台已识别的版本。</summary>
    internal void RefreshVersionLabel()
    {
        if (Package.Settings.ReleaseVersion.Length == 0 && string.IsNullOrEmpty(GetProperty(() => Version)))
            OnPropertyChanged(nameof(Version));
        OnPropertyChanged(nameof(SourceProblemTip));
    }

    /// <summary>是否为当前服务器上实际接受版本查询及服务指令的包。</summary>
    public bool IsActive
    {
        get => GetProperty(() => IsActive);
        set => SetProperty(() => IsActive, value);
    }

    /// <summary>是否绑定或已选中该包。</summary>
    public bool Selected
    {
        get => GetProperty(() => Selected);
        set => SetProperty(() => Selected, value);
    }
}
