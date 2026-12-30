using System.Windows.Media;

namespace Snet.Deploy;

/// <summary>工作台按 Daq 控制台方式管理日志跟随和监控图表配色。</summary>
public partial class Workbench : System.Windows.Controls.UserControl
{
    /// <summary>用于工作台日志和图表的 Snet 主题。</summary>
    internal LogEditorTheme LogTheme { get; }

    /// <summary>加载后定位到最新日志，暂停跟随时保留用户的阅读位置。</summary>
    public Workbench()
    {
        InitializeComponent();
        LogTheme = new(OutputBox, UpdateMonitorColors);
        OutputBox.Loaded += (_, _) => OutputBox.ScrollToEnd();
        OutputBox.TextChanged += (_, _) =>
        {
            if (DataContext is MainWindowModel { Follow: true })
                OutputBox.ScrollToEnd();
        };
    }

    /// <summary>用当前主题校正后的日志颜色更新监控曲线。</summary>
    /// <param name="cpu">处理器曲线颜色。</param>
    /// <param name="ram">内存曲线颜色。</param>
    void UpdateMonitorColors(Color cpu, Color ram)
    {
        var cpuBrush = new SolidColorBrush(cpu);
        var ramBrush = new SolidColorBrush(ram);
        cpuBrush.Freeze();
        ramBrush.Freeze();
        Resources["MonitorCpuBrush"] = cpuBrush;
        Resources["MonitorRamBrush"] = ramBrush;
    }
}
