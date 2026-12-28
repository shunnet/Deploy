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
        Selected = selected;
    }

    /// <summary>共享包的只读快照。</summary>
    public PackageProfile Package { get; }

    /// <summary>当前服务器上该包的浏览器地址，未关联或未配置时为空。</summary>
    public Uri? VisitAddress { get; private set; }

    /// <summary>鼠标悬停时显示实际访问地址或无法访问的原因。</summary>
    public string VisitHint => VisitAddress != null
        ? Translate("在浏览器中访问", "Open in browser") + " · " + VisitAddress.AbsoluteUri
        : !Selected ? Translate("请选择已关联此部署包的服务器", "Select a server linked to this package")
        : Translate("请检查服务器地址和部署包的监听端口", "Check the server address and package listening port");

    /// <summary>切换服务器、更新配置或切换语言时同步访问地址及提示。</summary>
    /// <param name="host">当前服务器的地址，未选择服务器时为空。</param>
    internal void RefreshVisitAddress(string? host)
    {
        VisitAddress = Selected ? Package.GetVisitAddress(host) : null;
        OnPropertyChanged(nameof(VisitHint));
    }

    /// <summary>后台识别成功时展示实际版本，其余情况按当前语言实时取得手动值或默认标签。</summary>
    public string Version
    {
        get => GetProperty(() => Version) ?? Package.Version;
        set => SetProperty(() => Version, value);
    }

    /// <summary>切换语言时只刷新自动标签，不覆盖后台已识别的版本。</summary>
    internal void RefreshVersionLabel()
    {
        if (Package.Settings.ReleaseVersion.Length == 0 && GetProperty(() => Version) == null)
            OnPropertyChanged(nameof(Version));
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
