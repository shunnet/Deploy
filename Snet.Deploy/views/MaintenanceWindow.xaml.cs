using Microsoft.Win32;
using System.ComponentModel;
using SnetMessageBox = Snet.Windows.Controls.message.MessageBox;
using SnetMessageButton = Snet.Windows.Controls.@enum.MessageBoxButton;
using SnetMessageImage = Snet.Windows.Controls.@enum.MessageBoxImage;

namespace Snet.Deploy;

/// <summary>从主界面打开的批量运维弹窗，独立的多选范围不会改变主窗口当前服务器。</summary>
public partial class MaintenanceWindow : WindowBase
{
    bool closing;

    /// <summary>配置图标、工作区尺寸和确认入口，独立加载本机偏好。</summary>
    /// <param name="engine">主界面冻结的项目范围及运维后端。</param>
    /// <param name="diagnose">是否在首次加载后立即诊断唯一服务器的当前部署包。</param>
    internal MaintenanceWindow(MaintenanceEngine engine, bool diagnose = false)
    {
        InitializeComponent();
        Icon = Application.Current.MainWindow?.Icon;
        Width = Math.Min(1160, SystemParameters.WorkArea.Width - 30);
        Height = Math.Min(810, SystemParameters.WorkArea.Height - 35);
        MinWidth = Math.Min(960, Width);
        MinHeight = Math.Min(680, Height);
        Model = new(engine)
        {
            ConfirmExecution = (steps, options) => new MaintenanceConfirmation(this, steps, options).ShowDialog() == true,
            ChooseReport = ChooseReport,
            ConfirmPlan = message => SnetMessageBox.Show(message, App.Translate("运维方案"),
                SnetMessageButton.OKCancel, SnetMessageImage.Question, this)
        };
        Title = (diagnose ? App.Translate("DiagnoseCurrentService") : App.Translate("批量运维")) + " · " + Model.Scope;
        _ = new LogEditorTheme(ResultLog);
        _ = new LogEditorTheme(HistoryLog);
        ResultLog.TextChanged += (_, _) =>
        {
            if (Model.HasSelection)
                ResultLog.ScrollToHome();
            else
                ResultLog.ScrollToEnd();
        };
        DataContext = Model;
        HostSearch.LostKeyboardFocus += (_, _) => HostSearch.GetBindingExpression(System.Windows.Controls.TextBox.TextProperty)?.UpdateSource();
        TaskScroll.SizeChanged += (_, change) =>
        {
            if (change.HeightChanged && change.NewSize.Height < change.PreviousSize.Height &&
                (Model.ShowCommand || Model.ShowPackage || Model.ShowTime))
                TaskScroll.ScrollToBottom();
        };
        Model.PropertyChanged += OnModelChanged;
        Loaded += async (_, _) =>
        {
            await Model.LoadAsync();
            if (diagnose && !closing && IsVisible)
            {
                diagnose = false;
                await Model.DiagnoseCurrentAsync();
            }
        };
    }

    /// <summary>当前运维会话，仅在本窗口内有效。</summary>
    internal MaintenanceWindowModel Model { get; }

    /// <summary>通过桌面文件选择器确定报告保存位置。</summary>
    /// <returns>用户确认的路径，取消则为空。</returns>
    string? ChooseReport()
    {
        var dialog = new SaveFileDialog
        {
            Filter = App.Translate("ArchiveExcelZipExcelSummaryXlsx"),
            FileName = $"snet-maintenance-{DateTime.Now:yyyyMMdd-HHmmss}",
            AddExtension = true,
            OverwritePrompt = true
        };
        return dialog.ShowDialog(this) == true ? dialog.FileName : null;
    }

    /// <summary>关闭时请求取消活动批次，等待已派发命令归还资源，避免提前释放主窗口。</summary>
    /// <param name="e">可取消的关闭请求。</param>
    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (!e.Cancel && Model.Busy)
        {
            e.Cancel = true;
            closing = true;
            Model.Cancel();
        }
    }

    /// <summary>处理后台操作结束后的延迟关闭。</summary>
    /// <param name="sender">活动窗口模型。</param>
    /// <param name="e">变更属性。</param>
    void OnModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (closing && e.PropertyName == nameof(Model.Busy) && Model.Editable)
            Dispatcher.InvokeAsync(Close);
        if (!closing && IsVisible && (e.PropertyName == nameof(Model.CustomTime) && Model.CustomTime
            || e.PropertyName == nameof(Model.ShowTime) && Model.ShowTime
            || e.PropertyName == nameof(Model.ShowCommand) && Model.ShowCommand
            || e.PropertyName == nameof(Model.ShowPackage) && Model.ShowPackage))
            Dispatcher.InvokeAsync(TaskScroll.ScrollToBottom, System.Windows.Threading.DispatcherPriority.Loaded);
    }

    /// <summary>解除窗口事件与模型回调。</summary>
    /// <param name="e">关闭事件。</param>
    protected override void OnClosed(EventArgs e)
    {
        Model.PropertyChanged -= OnModelChanged;
        Model.ConfirmExecution = null;
        Model.ChooseReport = null;
        Model.ConfirmPlan = null;
        base.OnClosed(e);
    }
}
