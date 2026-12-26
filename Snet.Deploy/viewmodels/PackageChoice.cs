namespace Snet.Deploy;

/// <summary>单个可选部署包，编辑对话框中的选择不直接修改原服务器。</summary>
internal sealed class PackageChoice : BindNotify
{
    /// <summary>初始化包引用和勾选状态。</summary>
    public PackageChoice(PackageProfile package, bool selected)
    {
        Package = package;
        Version = package.Version;
        Selected = selected;
    }

    /// <summary>共享包的只读快照。</summary>
    public PackageProfile Package { get; }

    /// <summary>手动版本或后台识别的本地文件版本。</summary>
    public string Version
    {
        get => GetProperty(() => Version) ?? "";
        set => SetProperty(() => Version, value);
    }

    /// <summary>是否绑定或已选中该包。</summary>
    public bool Selected
    {
        get => GetProperty(() => Selected);
        set => SetProperty(() => Selected, value);
    }
}
