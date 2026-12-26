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
    public Task<bool> ConfirmAsync(string title, string message) =>
        SnetMessageBox.Show(message, title, SnetMessageButton.OKCancel, SnetMessageImage.Question, Owner);

    /// <summary>绑定编辑模型，保存失败时继续停留在窗口中。</summary>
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

    /// <summary>等待自检完成后才允许确认。</summary>
    public bool Review(ImportViewModel review)
    {
        var dialog = new WorkspaceDialog(Owner, Translate("导入自检", "Import checks"), 780, 620, review);
        dialog.Accept.SetBinding(UIElement.IsEnabledProperty, new Binding(nameof(review.Completed)));
        dialog.Loaded += async (_, _) => await review.CheckAsync();
        return dialog.ShowDialog() == true;
    }

    /// <summary>选择本地 JSON 文件。</summary>
    public string? ChooseJson(bool save)
    {
        FileDialog picker = save ? new SaveFileDialog { FileName = "snet-servers.json" } : new OpenFileDialog();
        picker.Filter = "JSON|*.json";
        return picker.ShowDialog(Owner) == true ? picker.FileName : null;
    }

    /// <summary>读取剪贴板中的服务配置。</summary>
    public string PasteText() => Clipboard.GetText();

    /// <summary>向系统剪贴板写入日志或服务配置。</summary>
    public Task CopyAsync(string text)
    {
        Clipboard.SetText(text);
        return Task.CompletedTask;
    }
}
