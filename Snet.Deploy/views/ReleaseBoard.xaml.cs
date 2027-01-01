namespace Snet.Deploy;

/// <summary>使用工作台相同的 Snet 窗口和主题；关闭及取消不会更改记录。</summary>
public partial class ReleaseBoard : WindowBase
{
    /// <summary>按工作区限制窗口大小，绑定历史或预览快照。</summary>
    /// <param name="model">不含凭据的展示模型。</param>
    internal ReleaseBoard(ReleaseBoardModel model)
    {
        InitializeComponent();
        Icon = Application.Current.MainWindow?.Icon;
        Title = model.Title;
        Width = Math.Min(960, SystemParameters.WorkArea.Width - 30);
        Height = Math.Min(580, SystemParameters.WorkArea.Height - 35);
        MinWidth = Math.Min(760, Width);
        MinHeight = Math.Min(380, Height);
        DataContext = model;
        ContinueButton.Command = new RelayCommand(() => DialogResult = true);
        DismissButton.Command = new RelayCommand(Close);
    }
}
