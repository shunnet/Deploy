using Microsoft.Win32;
using System.Windows.Data;
using SnetMessageBox = Snet.Windows.Controls.message.MessageBox;
using SnetMessageButton = Snet.Windows.Controls.@enum.MessageBoxButton;
using SnetMessageImage = Snet.Windows.Controls.@enum.MessageBoxImage;

namespace Snet.Deploy;

/// <summary>适配工作台模态对话框、系统文件选择器与剪贴板。</summary>
internal sealed class DesktopDialogs : IDesktopDialogs
{
    /// <summary>延迟获取窗口，避免与主窗口模型循环依赖。</summary>
    static Window Owner => Application.Current.MainWindow;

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
        var dialog = new WorkspaceDialog(Owner, Translate("发布策略设置", "Rollout settings"), 560, 330, editor);
        dialog.Accept.ToolTip = Translate("应用", "Apply");
        return dialog.ShowDialog() == true;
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

    /// <summary>选择本地 JSON 文件。</summary>
    /// <param name="save">导出时为真，导入时为假。</param>
    /// <returns>选中的 JSON 文件名，取消时为空。</returns>
    public string? ChooseJson(bool save)
    {
        FileDialog picker = save ? new SaveFileDialog { FileName = "snet-servers.json" } : new OpenFileDialog();
        picker.Filter = "JSON|*.json";
        return picker.ShowDialog(Owner) == true ? picker.FileName : null;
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
