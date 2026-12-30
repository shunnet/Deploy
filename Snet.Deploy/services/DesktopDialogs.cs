using Microsoft.Win32;
using System.Diagnostics;
using System.Windows.Data;
using SnetMessageBox = Snet.Windows.Controls.message.MessageBox;
using SnetMessageButton = Snet.Windows.Controls.@enum.MessageBoxButton;
using SnetMessageImage = Snet.Windows.Controls.@enum.MessageBoxImage;

namespace Snet.Deploy;

/// <summary>适配工作台模态对话框、系统文件选择器、浏览器与剪贴板。</summary>
internal sealed class DesktopDialogs : IDesktopDialogs
{
    /// <summary>在后台调用系统的网页关联程序，避免阻塞界面。</summary>
    /// <param name="address">不含凭据的 HTTP 或 HTTPS 访问地址。</param>
    /// <returns>启动请求完成后释放本地进程句柄，浏览器保持运行。</returns>
    public Task OpenBrowserAsync(Uri address)
    {
        if (!address.IsAbsoluteUri || address.Scheme is not ("http" or "https") || address.UserInfo.Length != 0)
            throw new ArgumentException(Translate("无效的访问地址", "Invalid web address"), nameof(address));
        return Task.Run(() =>
        {
            using var browser = Process.Start(new ProcessStartInfo(address.AbsoluteUri) { UseShellExecute = true });
        });
    }

    /// <summary>延迟获取窗口，避免与主窗口模型循环依赖。</summary>
    static Window Owner => Application.Current.MainWindow;

    /// <summary>仅允许选择一个现有项目或 ZIP，不从导入文件推断浏览目录。</summary>
    /// <param name="name">当前修改的部署包名称。</param>
    /// <returns>新来源的本机路径，取消时为空。</returns>
    public string? ChoosePackageSource(string name)
    {
        var picker = new OpenFileDialog
        {
            Title = Translate("重新定位部署包", "Locate package") + " · " + name,
            Filter = Translate("项目或 ZIP", "Project or ZIP") + "|*.csproj;*.zip",
            CheckFileExists = true
        };
        return picker.ShowDialog(Owner) == true ? picker.FileName : null;
    }

    /// <summary>使用 Snet 主窗口的消息框队列，只有明确确认才继续操作。</summary>
    /// <param name="title">对话框标题。</param>
    /// <param name="message">供用户核对的正文。</param>
    /// <returns>用户明确确认时返回真。</returns>
    public Task<bool> ConfirmAsync(string title, string message) =>
        SnetMessageBox.Show(message, title, SnetMessageButton.OKCancel, SnetMessageImage.Question, Owner);

    /// <summary>绑定编辑模型，保存失败时继续停留在窗口中。</summary>
    /// <param name="editor">服务器编辑副本。</param>
    public void Edit(ServerEditorViewModel editor)
    {
        var dialog = new WorkspaceDialog(Owner, editor.Title, 1040, 576, editor);
        dialog.MinWidth = Math.Min(860, dialog.Width);
        dialog.MinHeight = Math.Min(490, dialog.Height);
        dialog.Accept.Command = editor.SaveCommand;
        dialog.Accept.ToolTip = Translate("保存", "Save");
        editor.Saved += dialog.Close;
        try
        {
            dialog.ShowDialog();
        }
        finally { editor.Saved -= dialog.Close; }
    }

    /// <summary>打开部署包编辑器并在成功保存后关闭。</summary>
    /// <param name="editor">部署包编辑副本。</param>
    public void EditPackage(PackageEditorViewModel editor)
    {
        var owner = Owner.OwnedWindows.OfType<WorkspaceDialog>().FirstOrDefault(window => window.IsActive) ?? Owner;
        var dialog = new WorkspaceDialog(owner, editor.Title, 1180, 704, editor);
        dialog.MinWidth = Math.Min(1020, dialog.Width);
        dialog.MinHeight = Math.Min(610, dialog.Height);
        dialog.Accept.Command = editor.SaveCommand;
        dialog.Accept.ToolTip = Translate("保存", "Save");
        editor.Saved += dialog.Close;
        try
        {
            dialog.ShowDialog();
        }
        finally { editor.Saved -= dialog.Close; }
    }

    /// <summary>用工作台统一弹窗编辑共享发布策略。</summary>
    /// <param name="editor">当前发布策略的编辑副本。</param>
    /// <returns>仅在用户点击应用时返回真。</returns>
    public bool EditRollout(RolloutEditorViewModel editor)
    {
        var dialog = new WorkspaceDialog(Owner, Translate("发布策略设置", "Rollout settings"), 580, 468, editor);
        dialog.Accept.ToolTip = Translate("应用", "Apply");
        dialog.Accept.SetBinding(UIElement.IsEnabledProperty, new Binding(nameof(editor.CanApply)));
        return dialog.ShowDialog() == true && editor.CanApply;
    }

    /// <summary>等待自检完成后才允许确认。</summary>
    /// <param name="review">导入审核模型。</param>
    /// <returns>用户确认导入时返回真。</returns>
    public bool Review(ImportViewModel review)
    {
        var dialog = new WorkspaceDialog(Owner, Translate("导入自检", "Import checks"), 780, 620, review);
        dialog.Accept.SetBinding(UIElement.IsEnabledProperty, new Binding(nameof(review.Completed)));
        dialog.Loaded += async (_, _) => await review.CheckAsync();
        return dialog.ShowDialog() == true;
    }

    /// <summary>区分本机加密备份和跨设备清单，导入时两种格式均可选择。</summary>
    /// <param name="save">导出时为真，导入时为假。</param>
    /// <param name="backup">完整配置使用独立扩展名，避免误当成可公开的清单。</param>
    /// <returns>选中的路径，取消时为空。</returns>
    public string? ChooseConfiguration(bool save, bool backup = false)
    {
        string local = Translate("完整配置备份（当前 Windows 账户）", "Full backup (current Windows account)") + "|*.snetbackup";
        string shared = Translate("服务器与部署包清单", "Server and package manifest") + "|*.json";
        FileDialog picker = save ? new SaveFileDialog
        {
            FileName = backup ? $"Snet.Deploy-{DateTime.Now:yyyyMMdd-HHmmss}.snetbackup" : "snet-servers.json",
            DefaultExt = backup ? ".snetbackup" : ".json",
            Filter = backup ? local : shared
        } : new OpenFileDialog
        {
            Filter = Translate("服务器清单或本机配置备份", "Server manifest or local backup") +
                "|*.json;*.snetbackup|" + shared + "|" + local
        };
        return picker.ShowDialog(Owner) == true ? picker.FileName : null;
    }

    /// <summary>写回文件期间锁定工作台，避免旧会话重新保存设置。失败时恢复交互。</summary>
    /// <param name="restore">返回原文件备份位置的异步恢复操作。</param>
    /// <returns>本次恢复和退出提示的任务。</returns>
    public async Task RestoreAndCloseAsync(Func<Task<string?>> restore)
    {
        var owner = Owner;
        owner.IsEnabled = false;
        string? previous;
        try { previous = await restore(); }
        finally { owner.IsEnabled = true; }
        var message = Translate("配置已恢复。关闭后请重新打开 Snet.Deploy。", "Settings restored. Reopen Snet.Deploy after it closes.");
        if (previous != null)
            message += "\n\n" + Translate("原配置已备份至 ", "Previous settings saved in ") + Path.Combine(Config.Root, previous);
        try
        {
            await SnetMessageBox.Show(message, Translate("恢复完成", "Restore complete"),
                SnetMessageButton.OK, SnetMessageImage.Information, owner);
        }
        finally { Application.Current.Shutdown(); }
    }

    /// <summary>选择日志副本位置，不把日志自动写入服务器配置目录。</summary>
    /// <returns>选中的文本文件路径，取消时为空。</returns>
    public string? ChooseLog()
    {
        var picker = new SaveFileDialog { Filter = "Log|*.log|Text|*.txt", FileName = $"snet-deploy-{DateTime.Now:yyyyMMdd-HHmmss}.log" };
        return picker.ShowDialog(Owner) == true ? picker.FileName : null;
    }

    /// <summary>读取剪贴板中的服务配置。</summary>
    /// <returns>剪贴板中的纯文本。</returns>
    public string PasteText() => Clipboard.GetText();

    /// <summary>向系统剪贴板写入日志或服务配置。</summary>
    /// <param name="text">要复制的纯文本。</param>
    /// <returns>剪贴板写入完成的任务。</returns>
    public Task CopyAsync(string text)
    {
        Clipboard.SetText(text);
        return Task.CompletedTask;
    }
}
