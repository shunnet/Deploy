namespace Snet.Deploy;

/// <summary>窗口、文件选择、浏览器与剪贴板的视图边界。</summary>
internal interface IDesktopDialogs
{
    /// <summary>通过系统默认浏览器打开部署包地址。</summary>
    /// <param name="address">已根据所选服务器生成的 HTTP 或 HTTPS 地址。</param>
    /// <returns>系统接收打开请求的任务，不等待浏览器退出。</returns>
    Task OpenBrowserAsync(Uri address);

    /// <summary>请求用户确认操作。</summary>
    /// <param name="title">对话框标题。</param>
    /// <param name="message">供用户核对的正文。</param>
    /// <returns>用户明确确认时返回真。</returns>
    Task<bool> ConfirmAsync(string title, string message);

    /// <summary>显示连接和发布属性面板。</summary>
    /// <param name="editor">服务器编辑副本。</param>
    void Edit(ServerEditorViewModel editor);

    /// <summary>显示独立部署包编辑器。</summary>
    /// <param name="editor">部署包编辑副本。</param>
    void EditPackage(PackageEditorViewModel editor);

    /// <summary>为仍保留原配置的共享包重新选择本机发布来源。</summary>
    /// <param name="name">部署包名称。</param>
    /// <returns>确认的项目或 ZIP 绝对路径，取消时为空。</returns>
    string? ChoosePackageSource(string name);

    /// <summary>编辑工作台共用的发布策略。</summary>
    /// <param name="editor">可丢弃的发布策略副本。</param>
    /// <returns>确认应用时返回真。</returns>
    bool EditRollout(RolloutEditorViewModel editor);

    /// <summary>打开导入检查并等待确认。</summary>
    /// <param name="review">导入审核模型。</param>
    /// <returns>用户确认导入时返回真。</returns>
    bool Review(ImportViewModel review);

    /// <summary>选择交换清单或加密备份的导入、导出路径。</summary>
    /// <param name="save">导出时为真，导入时为假。</param>
    /// <param name="backup">是否导出完整配置备份。</param>
    /// <returns>选中的配置文件名，取消时为空。</returns>
    string? ChooseConfiguration(bool save, bool backup = false);

    /// <summary>恢复期间禁止修改工作台，成功后提示备份位置并结束本次会话。</summary>
    /// <param name="restore">用户已确认的恢复操作，返回被替换配置的备份目录。</param>
    /// <returns>工作台关闭或恢复失败的任务。</returns>
    Task RestoreAndCloseAsync(Func<Task<string?>> restore);

    /// <summary>选择当前可见日志的纯文本导出文件。</summary>
    /// <returns>用户选中的文件路径，取消时为空。</returns>
    string? ChooseLog();

    /// <summary>读取剪贴板的纯文本。</summary>
    /// <returns>剪贴板中的纯文本。</returns>
    string PasteText();

    /// <summary>复制日志或服务文本。</summary>
    /// <param name="text">要复制的纯文本。</param>
    /// <returns>剪贴板写入完成的任务。</returns>
    Task CopyAsync(string text);
}
