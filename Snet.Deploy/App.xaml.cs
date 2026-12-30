global using System.IO;
global using System.Windows;
global using Snet.Windows.Core.mvvm;
global using CommunityToolkit.Mvvm.Input;
global using Snet.Windows.Core;
global using Ui = Wpf.Ui.Controls;
global using static Snet.Deploy.Language;

using Snet.Windows.Core.handler;
using Microsoft.Extensions.DependencyInjection;
using System.Windows.Threading;

namespace Snet.Deploy;

/// <summary>WpfMUI 桌面入口，统一加载 Snet 主题和窗口。</summary>
public partial class App : Application
{
    DesktopInstance? instance;
    Mutex? smokeSession;
    bool servicesReady;
    int activationPending;

    /// <summary>真实工作台的本机启动项入口，离线预览及验证进程不接触用户注册表。</summary>
    internal WindowsStartup? StartupRegistration { get; private set; }

    /// <summary>将演示及验证选项传给主窗口。</summary>
    /// <param name="e">包含离线预览参数的启动事件。</param>
    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        bool smoke = e.Args.Contains("--smoke");
        if (smoke && !await TryEnterSmokeAsync())
        {
            File.WriteAllText("smoke-error.txt", "Another WPF smoke check is still using this desktop.");
            Shutdown(1);
            return;
        }
        var options = new StartupOptions(smoke || e.Args.Contains("--preview"), smoke, e.Args);
        if (!options.Preview)
        {
            instance = new DesktopInstance(AppContext.BaseDirectory);
            if (await instance.WakeExistingAsync(Path.Combine(Config.Root, "workbench.json")))
            {
                Shutdown();
                return;
            }
            StartupRegistration = new WindowsStartup(AppContext.BaseDirectory);
        }

        // WindowBase 首次加载会修改系统拖动设置。即便用户清理配置，也先恢复跳过标记。
        var marker = Path.Combine(Snet.Windows.Core.handler.WindowHandler.BasePath, "registrie.ini");
        if (!File.Exists(marker))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(marker)!);
            using var file = new FileStream(marker, FileMode.OpenOrCreate, FileAccess.Write);
        }
        if (options.Preview && options.Smoke)
            LanguageHandler.SetLanguage(e.Args.Contains("--en") ? Snet.Model.@enum.LanguageType.en : Snet.Model.@enum.LanguageType.zh);
        InjectionWpf.AddService(services =>
        {
            services.AddSingleton(options);
            services.AddSingleton<IDesktopDialogs, DesktopDialogs>();
        });
        servicesReady = true;
        var window = InjectionWpf.Window<MainWindow, MainWindowModel>(true);
        window.Show();
        instance?.Listen(QueueActivation);
    }

    /// <summary>同一 Windows 会话的中英文、不同位数自检共用输入桌面，串行显示以免相互夺取捕获。</summary>
    /// <returns>是否在限时内由当前界面线程获得自检窗口使用权。</returns>
    async Task<bool> TryEnterSmokeAsync()
    {
        var gate = new Mutex(false, @"Local\Snet.Deploy.WpfSmoke");
        var timer = System.Diagnostics.Stopwatch.StartNew();
        while (timer.Elapsed < TimeSpan.FromSeconds(90))
        {
            try
            {
                if (gate.WaitOne(0))
                {
                    smokeSession = gate;
                    return true;
                }
            }
            catch (AbandonedMutexException)
            {
                // 前一个自检异常终止，当前线程已经接管互斥量。
                smokeSession = gate;
                return true;
            }
            await Task.Delay(200);
        }
        gate.Dispose();
        return false;
    }

    /// <summary>将短时间重复启动合并成一次界面请求，优先让首次布局和隐藏策略执行完成。</summary>
    void QueueActivation()
    {
        if (!Dispatcher.HasShutdownStarted && Interlocked.Exchange(ref activationPending, 1) == 0)
            Dispatcher.InvokeAsync(RestoreWindow, DispatcherPriority.Background);
    }

    /// <summary>等工作台准备好后再还原窗口，避免首次加载时启动隐藏覆盖唤醒请求。</summary>
    async void RestoreWindow()
    {
        try
        {
            if (MainWindow is not Snet.Deploy.MainWindow window || window.DataContext is not MainWindowModel model)
                return;
            await model.WorkspaceReady;
            await Dispatcher.Yield(DispatcherPriority.Background);
            if (!Dispatcher.HasShutdownStarted && window == MainWindow)
                window.RestoreFromTray();
        }
        finally { Interlocked.Exchange(ref activationPending, 0); }
    }

    /// <summary>退出时释放 Snet 容器持有的服务。</summary>
    /// <param name="e">应用退出事件。</param>
    protected override void OnExit(ExitEventArgs e)
    {
        instance?.Dispose();
        if (servicesReady)
            InjectionWpf.ClearService();
        smokeSession?.ReleaseMutex();
        smokeSession?.Dispose();
        base.OnExit(e);
    }
}
