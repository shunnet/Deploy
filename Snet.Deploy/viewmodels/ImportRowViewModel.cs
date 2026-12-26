namespace Snet.Deploy;

/// <summary>一条待审核配置及其本地和远端检查结果。</summary>
internal sealed class ImportRowViewModel : BindNotify
{
    /// <summary>按自检结论设置默认勾选状态。</summary>
    public ImportRowViewModel(Target server, string report, bool allowed, bool passed)
    {
        Server = server;
        Report = report;
        Allowed = allowed;
        Selected = passed;
    }

    /// <summary>待导入的未信任目标。</summary>
    public Target Server
    {
        get;
    }

    /// <summary>检查明细。</summary>
    public string Report
    {
        get;
    }

    /// <summary>结构和路径冲突时禁止勾选。</summary>
    public bool Allowed
    {
        get;
    }

    /// <summary>通过所有检查时默认选中。</summary>
    public bool Selected
    {
        get => GetProperty(() => Selected);
        set => SetProperty(() => Selected, value);
    }
}
