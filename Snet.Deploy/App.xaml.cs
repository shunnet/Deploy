global using System.IO;
global using System.Windows;
global using Snet.Windows.Core.mvvm;
global using CommunityToolkit.Mvvm.Input;
global using Snet.Windows.Core;
global using Ui = Wpf.Ui.Controls;
global using static Snet.Deploy.Language;

using Snet.Windows.Core.handler;
using Microsoft.Extensions.DependencyInjection;

namespace Snet.Deploy;

/// <summary>WpfMUI 桌面入口，统一加载 Snet 主题和窗口。</summary>
public partial class App : Application
{
    /// <summary>将演示及验证选项传给主窗口。</summary>
    /// <param name="e">包含离线预览参数的启动事件。</param>
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        // WindowBase 首次加载会修改系统拖动设置。即便用户清理配置，也先恢复跳过标记。
        var marker = Path.Combine(Snet.Windows.Core.handler.WindowHandler.BasePath, "registrie.ini");
        if (!File.Exists(marker))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(marker)!);
            using var file = new FileStream(marker, FileMode.OpenOrCreate, FileAccess.Write);
        }
        var options = new StartupOptions(e.Args.Contains("--preview"), e.Args.Contains("--smoke"), e.Args);
        if (options.Preview && options.Smoke)
            LanguageHandler.SetLanguage(e.Args.Contains("--en") ? Snet.Model.@enum.LanguageType.en : Snet.Model.@enum.LanguageType.zh);
        InjectionWpf.AddService(services =>
        {
            services.AddSingleton(options);
            services.AddSingleton<IDesktopDialogs, DesktopDialogs>();
        });
        var window = InjectionWpf.Window<MainWindow, MainWindowModel>(true);
        window.Show();
    }

    /// <summary>退出时释放 Snet 容器持有的服务。</summary>
    /// <param name="e">应用退出事件。</param>
    protected override void OnExit(ExitEventArgs e)
    {
        InjectionWpf.ClearService();
        base.OnExit(e);
    }
}
