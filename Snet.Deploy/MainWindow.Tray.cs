using System.Windows.Threading;

namespace Snet.Deploy;

/// <summary>工作台的托盘生命周期，明确区分隐藏、主动退出和系统注销。</summary>
public partial class MainWindow
{
    TrayController? tray;
    bool exitRequested;
    bool exitConfirmed;
    bool confirmingExit;
    bool waitingForTasks;
    bool sessionEnding;
    bool activationRequested;

    /// <summary>首次显示后注册通知图标，只有 Windows 接受图标后才允许隐藏窗口。</summary>
    internal void InitializeTray()
    {
        if (tray != null || !IsLoaded)
            return;
        tray = new TrayController(this, Model);
        Application.Current.SessionEnding += OnSessionEnding;
        Closed += (_, _) => Application.Current.SessionEnding -= OnSessionEnding;
        if (tray.Register() && Model.TraySettings.StartHidden && !activationRequested)
            TryHideToTray();
    }

    /// <summary>系统注销时跳过隐藏逻辑，允许系统关闭已有窗口。</summary>
    /// <param name="sender">当前应用。</param>
    /// <param name="e">系统结束会话通知。</param>
    void OnSessionEnding(object sender, SessionEndingCancelEventArgs e) => sessionEnding = !e.Cancel;

    /// <summary>确保在当前工作台没有阻塞操作的对话框。</summary>
    internal bool TrayAvailable => IsLoaded && IsEnabled && !messageOpen && !confirmingExit && !waitingForTasks &&
        !waitingForViewSave && !OwnedWindows.Cast<Window>().Any(child => child.IsVisible);

    /// <summary>不销毁内容或数据上下文，保留会话、选择、正在执行的命令及队列。</summary>
    /// <returns>托盘图标可用且窗口已安全隐藏。</returns>
    internal bool TryHideToTray()
    {
        if (tray == null || !TrayAvailable || !tray.EnsureRegistered())
            return false;
        Hide();
        Model.SetTrayVisibility(true);
        return true;
    }

    /// <summary>从托盘或再次启动的进程唤醒窗口，优先激活已有对话框。</summary>
    internal void RestoreFromTray()
    {
        activationRequested = true;
        if (Dispatcher.HasShutdownStarted || !IsLoaded && !Model.InTray)
            return;
        if (!IsVisible)
            Show();
        if (WindowState == WindowState.Minimized)
            WindowState = Model.WindowLayout.Maximized ? WindowState.Maximized : WindowState.Normal;
        Model.SetTrayVisibility(false);
        var active = OwnedWindows.Cast<Window>().LastOrDefault(child => child.IsVisible) ?? this;
        active.Activate();
    }

    /// <summary>显式退出时先恢复工作台，让用户看到待完成操作和保存结果。</summary>
    internal void ExitFromTray()
    {
        RestoreFromTray();
        if (!TrayAvailable)
            return;
        exitRequested = true;
        Close();
    }

    /// <summary>退出时先确认，避免在窗口的 Closing 事件栈中嵌套调用 Close。</summary>
    /// <returns>确认完成及下一次异步关闭请求。</returns>
    async Task ConfirmTrayExitAsync()
    {
        if (confirmingExit)
            return;
        confirmingExit = true;
        try
        {
            await Dispatcher.Yield(DispatcherPriority.Normal);
            RestoreFromTray();
            if (await Model.ConfirmExitAsync() && IsLoaded)
            {
                exitRequested = exitConfirmed = true;
                await Dispatcher.InvokeAsync(Close, DispatcherPriority.Background);
            }
            else
                exitRequested = false;
        }
        catch (Exception ex)
        {
            exitConfirmed = exitRequested = false;
            Model.TrayWarning(ex.Message);
        }
        finally { confirmingExit = false; }
    }

    /// <summary>给取消、断点保存和回滚留出时间，超时保留窗口，不强制退出。</summary>
    /// <returns>任务结束后的关闭检查。</returns>
    async Task WaitForTasksAsync()
    {
        if (waitingForTasks)
            return;
        waitingForTasks = true;
        try
        {
            for (int i = 0; i < 120 && IsLoaded && !Dispatcher.HasShutdownStarted; i++)
            {
                await Task.Delay(250);
                if (!IsLoaded || Dispatcher.HasShutdownStarted)
                    return;
                if (!Model.TrayBusy && !Model.LocalFilesBusy)
                {
                    Close();
                    return;
                }
            }
            exitConfirmed = exitRequested = false;
            Model.TrayWarning(Translate("仍在清理任务，窗口已保留，请稍后再退出。", "Tasks are still finishing. The window will stay open. Try exiting again later."));
        }
        finally
        {
            waitingForTasks = false;
        }
    }
}
