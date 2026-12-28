using Microsoft.Win32;
using System.Windows.Data;

namespace Snet.Deploy;

/// <summary>文件页的本地路径选择、远端名称编辑、传输冲突确认与属性查看。</summary>
internal sealed class FileDialogs
{
    /// <summary>在打开对话框时获取工作台，避免提前捕获未完成初始化的窗口。</summary>
    static Window Owner => Application.Current.MainWindow;

    /// <summary>一次选择多个待上传的本地文件。</summary>
    /// <returns>用户确认的文件绝对路径，取消时返回空数组。</returns>
    public string[] PickFiles()
    {
        var picker = new OpenFileDialog
        {
            Title = Translate("选择要上传的文件", "Select files to upload"),
            Filter = Translate("所有文件|*.*", "All files|*.*"),
            Multiselect = true,
            CheckFileExists = true,
            DereferenceLinks = false
        };
        return picker.ShowDialog(Owner) == true ? picker.FileNames : [];
    }

    /// <summary>一次选择多个上传根目录，文件树由传输服务在后台枚举。</summary>
    /// <returns>用户确认的目录绝对路径，取消时返回空数组。</returns>
    public string[] PickFolders() => SelectFolders(true);

    /// <summary>为本次下载选择一个本地目标目录。</summary>
    /// <returns>选定的目录绝对路径，取消时返回空。</returns>
    public string? PickDestination() => SelectFolders(false).FirstOrDefault();

    /// <summary>使用带主窗口归属的系统目录选择器，支持同时选取多个文件夹。</summary>
    /// <param name="upload">为真时多选上传目录，为假时单选下载目录。</param>
    /// <returns>用户明确选定的目录列表。</returns>
    static string[] SelectFolders(bool upload)
    {
        var picker = new OpenFolderDialog
        {
            Title = upload ? Translate("选择要上传的文件夹", "Select folders to upload")
                           : Translate("选择下载目录", "Select download folder"),
            Multiselect = upload
        };
        return picker.ShowDialog(Owner) == true ? picker.FolderNames : [];
    }

    /// <summary>在同一父目录内新建、解压或更改条目名称。</summary>
    /// <param name="parent">所在的远端绝对路径。</param>
    /// <param name="original">重命名或解压时为当前名称，新建时为空。</param>
    /// <param name="extract">是否以解压模式打开名称编辑框。</param>
    /// <returns>验证通过的新名称，取消或未修改时返回空。</returns>
    public string? PromptName(string parent, string? original, bool extract = false)
    {
        var editor = new RemoteNameViewModel(parent, original, extract);
        var dialog = new WorkspaceDialog(Owner, editor.Title, 540, 282, editor) { MinHeight = 282 };
        dialog.Accept.ToolTip = editor.Title;
        dialog.Accept.IsDefault = true;
        dialog.Accept.SetBinding(UIElement.IsEnabledProperty, new Binding(nameof(editor.CanAccept)));
        return dialog.ShowDialog() == true && editor.CanAccept ? editor.Name : null;
    }

    /// <summary>逐个确认重名文件的处理方式，关闭窗口或取消时不授权任何覆盖。</summary>
    /// <param name="path">发生冲突的目标文件路径。</param>
    /// <returns>明确确认的操作与是否沿用于本批剩余冲突，取消时重置批量标记。</returns>
    public (ConflictChoice Choice, bool ApplyAll) Resolve(string path)
    {
        var editor = new FileConflictViewModel(path);
        var dialog = new WorkspaceDialog(Owner, Translate("发现同名文件", "File already exists"), 540, 372, editor);
        dialog.Accept.SetBinding(UIElement.IsEnabledProperty, new Binding(nameof(editor.CanAccept)));
        return dialog.ShowDialog() == true && editor.CanAccept
            ? (editor.Choice, editor.ApplyAll)
            : (ConflictChoice.Cancel, false);
    }

    /// <summary>显示本次目录读取的属性快照，查看和复制均不额外访问远端。</summary>
    /// <param name="entry">用户指定的目录条目。</param>
    public void Properties(RemoteEntry entry)
    {
        var dialog = new WorkspaceDialog(Owner, Translate("属性", "Properties"), 560, 386, new RemotePropertiesViewModel(entry));
        dialog.Accept.Visibility = Visibility.Collapsed;
        dialog.CancelButton.Margin = default;
        dialog.CancelButton.ToolTip = Translate("关闭", "Close");
        dialog.ShowDialog();
    }
}
