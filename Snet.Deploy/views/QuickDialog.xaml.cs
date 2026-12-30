namespace Snet.Deploy;

/// <summary>与工作台共用标题栏、主题及保存取消样式的命令编辑和审核窗口。</summary>
public partial class QuickDialog : WindowBase
{
    /// <summary>配置窗口尺寸并绑定独立草稿。</summary>
    /// <param name="owner">父窗口。</param>
    /// <param name="editor">编辑或审核模型。</param>
    internal QuickDialog(Window owner, QuickEditorViewModel editor)
    {
        InitializeComponent();
        Owner = owner;
        Icon = owner.Icon;
        Title = editor.Title;
        Width = Math.Min(670, SystemParameters.WorkArea.Width - 30);
        if (editor.Review) MinHeight = 260;
        double height = editor.Review ? Math.Clamp(165 + 82 * editor.Incoming.Length, 260, 586) : 586;
        Height = Math.Min(height, SystemParameters.WorkArea.Height - 35);
        DataContext = editor;
        if (!editor.Review)
            Loaded += (_, _) => NameInput.Focus();
    }

    /// <summary>变量插入目标为模板当前光标，用户可继续编辑。</summary>
    /// <param name="sender">插入按钮。</param>
    /// <param name="e">点击事件。</param>
    private void InsertVariable(object sender, RoutedEventArgs e)
    {
        if (DataContext is not QuickEditorViewModel editor) return;
        string token = "{{" + editor.Variable + "}}";
        int caret = CommandInput.SelectionStart;
        CommandInput.SelectedText = token;
        CommandInput.Focus();
        CommandInput.CaretIndex = caret + token.Length;
    }

    /// <summary>只有审核通过或草稿完整时才允许关闭。</summary>
    /// <param name="sender">确认按钮。</param>
    /// <param name="e">点击事件。</param>
    private void Accept(object sender, RoutedEventArgs e)
    {
        if (DataContext is QuickEditorViewModel editor && editor.Accept()) DialogResult = true;
    }
}
