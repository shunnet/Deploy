namespace Snet.Deploy;

/// <summary>统一弹窗标题、图标、确认和取消操作。</summary>
public partial class WorkspaceDialog : WindowBase
{
    /// <summary>按工作区域限制弹窗尺寸，继承父窗口图标。</summary>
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
    }
}
