namespace Snet.Deploy;

/// <summary>窗口、文件选择与剪贴板的视图边界。</summary>
internal interface IDesktopDialogs
{
    /// <summary>请求用户确认操作。</summary>
    Task<bool> ConfirmAsync(string title, string message);

    /// <summary>显示连接和发布属性面板。</summary>
    void Edit(ServerEditorViewModel editor);

    /// <summary>显示独立部署包编辑器。</summary>
    void EditPackage(PackageEditorViewModel editor);

    /// <summary>打开导入检查并等待确认。</summary>
    bool Review(ImportViewModel review);

    /// <summary>选择 JSON 的导入或导出路径。</summary>
    string? ChooseJson(bool save);

    /// <summary>读取剪贴板的纯文本。</summary>
    string PasteText();

    /// <summary>复制日志或服务文本。</summary>
    Task CopyAsync(string text);
}
