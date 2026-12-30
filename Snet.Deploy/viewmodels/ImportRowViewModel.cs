using MaterialDesignThemes.Wpf;

namespace Snet.Deploy;

/// <summary>一条待审核的服务器或独立部署包及其检查结果。</summary>
internal sealed class ImportRowViewModel : BindNotify
{
    /// <summary>按自检结论设置默认勾选状态。</summary>
    /// <param name="server">待导入的服务器或部署包信息。</param>
    /// <param name="report">自检报告。</param>
    /// <param name="allowed">是否允许勾选。</param>
    /// <param name="selectByDefault">是否默认勾选。</param>
    /// <param name="packageId">单独导入的部署包标识，服务器为空。</param>
    public ImportRowViewModel(Target server, string report, bool allowed, bool selectByDefault, Guid? packageId = null)
    {
        Server = server;
        Report = report;
        PackageId = packageId;
        Allowed = allowed;
        Selected = allowed && selectByDefault;
    }

    /// <summary>服务器配置或仅用于展示的部署包信息。</summary>
    public Target Server { get; }

    /// <summary>单独导入时使用的部署包标识。</summary>
    public Guid? PackageId { get; }

    /// <summary>区分部署包和服务器。</summary>
    public PackIconKind Icon => PackageId.HasValue ? PackIconKind.PackageVariantClosed : PackIconKind.Server;

    /// <summary>区分来源文件和 SSH 主机。</summary>
    public PackIconKind DetailIcon => PackageId.HasValue ? PackIconKind.FolderOpenOutline : PackIconKind.LanConnect;

    /// <summary>部署包的来源或服务器的 SSH 端点。</summary>
    public string Detail => PackageId.HasValue ? Server.Source : Server.Host == "" ? "—" : $"{Server.Host}:{Server.Port}";

    /// <summary>检查明细。</summary>
    public string Report { get; private set; }

    /// <summary>结构和路径冲突时禁止勾选。</summary>
    public bool Allowed { get; private set; }

    /// <summary>任一关联包缺少本机项目或 ZIP 时显示警告，仍可选择保留原有配置。</summary>
    public bool MissingSource { get; private set; }

    /// <summary>在 UI 线程发布自检结果，避免把尚未完成的行开放给用户选择。</summary>
    /// <param name="report">完整自检报告。</param>
    /// <param name="selectByDefault">是否默认选中。</param>
    /// <param name="missingSource">是否存在缺失的本地来源。</param>
    public void Complete(string report, bool selectByDefault, bool missingSource)
    {
        Allowed = true;
        Report = report;
        Server.Report = report;
        MissingSource = missingSource;
        Selected = selectByDefault;
        OnPropertyChanged(nameof(MissingSource));
        OnPropertyChanged(nameof(Report));
        OnPropertyChanged(nameof(Allowed));
    }

    /// <summary>允许默认勾选仅缺少来源文件的配置，结构冲突的行始终禁止选中。</summary>
    public bool Selected
    {
        get => GetProperty(() => Selected);
        set => SetProperty(() => Selected, Allowed && value);
    }
}
