namespace Snet.Deploy;

/// <summary>统一弹窗标题、图标、确认和取消操作。</summary>
public partial class WorkspaceDialog : WindowBase
{
    /// <summary>按工作区域限制弹窗尺寸，继承父窗口图标。</summary>
    /// <param name="owner">当前活动窗口。</param>
    /// <param name="title">本地化后的窗口标题。</param>
    /// <param name="width">首选宽度。</param>
    /// <param name="height">首选高度。</param>
    /// <param name="content">对应编辑器或导入自检的视图模型。</param>
    public WorkspaceDialog(Window owner, string title, int width, int height, object content)
    {
        InitializeComponent();
        Owner = owner;
        Icon = owner.Icon;
        Title = title;
        Width = Math.Min(width, SystemParameters.WorkArea.Width - 30);
        Height = Math.Min(height, SystemParameters.WorkArea.Height - 35);
        DataContext = content;
        Accept.Command = new RelayCommand(() => DialogResult = true);
        if (content is ServerEditorViewModel server)
        {
            server.OpenOverrideEditor = ShowOverrideEditor;
            server.ConfirmFingerprint = (caption, message) => Snet.Windows.Controls.message.MessageBox.Show(message, caption,
                Snet.Windows.Controls.@enum.MessageBoxButton.OKCancel, Snet.Windows.Controls.@enum.MessageBoxImage.Question, this);
        }
        if (content is EditorViewModel editor)
            editor.PropertyChanged += OnEditorChanged;
    }

    /// <summary>在服务器编辑器上方打开专属配置，应用后仅更新服务器草稿。</summary>
    /// <param name="editor">与共享部署包、服务器记录隔离的编辑模型。</param>
    void ShowOverrideEditor(PackageOverrideEditorViewModel editor)
    {
        var dialog = new WorkspaceDialog(this, editor.Title, 710, 636, editor);
        dialog.Accept.Command = editor.SaveCommand;
        dialog.Accept.ToolTip = Translate("应用到服务器草稿", "Apply to server draft");
        editor.Saved += dialog.Close;
        try { dialog.ShowDialog(); }
        finally { editor.Saved -= dialog.Close; }
    }

    /// <summary>名称编辑器首次呈现时聚焦并选中原文本，方便直接输入新名称。</summary>
    /// <param name="sender">名称输入框。</param>
    /// <param name="e">输入框加载事件。</param>
    void OnRemoteNameLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.TextBox input)
        {
            input.Focus();
            input.SelectAll();
        }
    }

    /// <summary>目标路径超长时先显示末尾文件名，保留滚动查看完整路径的能力。</summary>
    /// <param name="sender">冲突路径只读文本框。</param>
    /// <param name="e">文本框加载事件。</param>
    void OnConflictPathLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.TextBox path)
            path.ScrollToEnd();
    }

    /// <summary>保存期间冻结表单，消息层与标题栏仍由窗口负责。</summary>
    /// <param name="sender">当前编辑器。</param>
    /// <param name="e">变更的属性。</param>
    void OnEditorChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(EditorViewModel.IsSaving) || sender is not EditorViewModel editor)
            return;
        Body.IsEnabled = CancelButton.IsEnabled = !editor.IsSaving;
        SavingNote.Visibility = editor.IsSaving ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>写入期间拦截标题栏与快捷键关闭，避免用户误以为保存被撤销。</summary>
    /// <param name="e">关闭请求。</param>
    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        base.OnClosing(e);
        if (DataContext is EditorViewModel { IsSaving: true })
            e.Cancel = true;
    }

    /// <summary>编辑器关闭后停止未完成的检测，释放对当前窗口的引用。</summary>
    /// <param name="e">关闭事件。</param>
    protected override void OnClosed(EventArgs e)
    {
        if (DataContext is EditorViewModel editor)
            editor.PropertyChanged -= OnEditorChanged;
        if (DataContext is ServerEditorViewModel server)
        {
            server.TestCommand.Cancel();
            server.ConfirmFingerprint = null;
            server.OpenOverrideEditor = null;
        }
        if (DataContext is PackageEditorViewModel package)
            package.CancelDetection();
        base.OnClosed(e);
    }
}
