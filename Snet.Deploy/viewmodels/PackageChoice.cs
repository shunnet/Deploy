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
