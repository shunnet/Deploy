using System.Runtime.CompilerServices;

namespace Snet.Deploy;

/// <summary>文件页复用主机验证、单机互斥、停止和关闭流程。</summary>
internal sealed partial class MainWindowModel
{
    readonly ConditionalWeakTable<Target, FileBrowserViewModel> browsers = new();
    Task openingFiles = Task.CompletedTask;

    /// <summary>验证成功后才允许展示当前服务器的文件。</summary>
    public bool FilesVisible => Tab == 6 && HasConnection(Current);

    /// <summary>当前服务器的目录和传输队列。</summary>
    public FileBrowserViewModel? Files
    {
        get => GetProperty(() => Files);
        private set => SetProperty(() => Files, value);
    }

    /// <summary>每次进入自动读取，切换服务器不迁移上传队列。</summary>
    /// <param name="target">通过工作台验证的服务器。</param>
    void OpenFiles(Target target)
    {
        if (browsers.TryGetValue(target, out var previous) && !previous.MatchesServer)
            browsers.Remove(target);
        if (!browsers.TryGetValue(target, out var browser))
        {
            // 相同 SSH 身份可有多条服务器记录。只有首个工作区能认领磁盘断点，
            // 其它行仍可独立浏览、创建新任务，不会同时恢复或清空另一行的活动分片。
            var identity = DirectoryHistory.StorePath(target);
            var owner = items.FirstOrDefault(other => browsers.TryGetValue(other, out var open) && open.OwnsTransfers(identity));
            browser = new FileBrowserViewModel(target, preview, dialogs,
                (host, state, run, token) => RunOperationAsync(host, state, run,
                    host.State is TargetState.Deployed or TargetState.Ready ? host.State : TargetState.Connected, token),
                (host, message) => Log(DeploymentLog.Server(host.Name) + message, "SFTP", host),
                host =>
                {
                    if (host.State is TargetState.Transferring or TargetState.ManagingFiles or TargetState.Extracting || !IsolatedReadFailure(host))
                        MarkDisconnected(host);
                }, owner?.Name, PrepareInstall);
            browser.TransferCompleted += host => QueueTrayNotice(host, TrayNoticeKind.Transfer);
            browsers.Add(target, browser);
        }
        Files = browser;
        openingFiles = RunGuardedAsync(Files.ShowAsync);
    }

    /// <summary>仅从当前目录切入已核验主机的命令台，不向后台或已有会话发送命令。</summary>
    /// <param name="browser">发起右键操作的文件工作区。</param>
    /// <param name="installer">选中文件的一次性安装草稿。</param>
    void PrepareInstall(FileBrowserViewModel browser, RemoteInstaller installer)
    {
        if (closing || !FilesVisible || Files != browser || !ReferenceEquals(Current, browser.Server) || !browser.Ready)
            return;
        if (saving || IsBusy(browser.Server))
            throw new InvalidOperationException(App.Translate("ServerBusyTryInstallingAgainLater"));
        ShowTab(5, installer);
    }

    /// <summary>切换包会生成新的执行目标，保留同一连接的浏览位置、传输队列与历史。</summary>
    /// <param name="previous">原执行目标。</param>
    /// <param name="next">只替换了部署包配置的执行目标。</param>
    void RebindFiles(Target previous, Target next)
    {
        if (!browsers.TryGetValue(previous, out var browser) || !browser.Rebind(next))
            return;
        browsers.Remove(previous);
        browsers.Add(next, browser);
    }

    /// <summary>显式点击部署包时定位 Ubuntu 部署根目录，不更改未关联包的绑定。</summary>
    /// <param name="package">被点击的部署包。</param>
    void LocatePackage(PackageProfile package)
    {
        if (FilesVisible && Files is { } browser)
            _ = RunGuardedAsync(() => browser.LocateAsync(package.Settings.Folder));
    }

    /// <summary>取消离开页面后的目录读取。已开始的传输仍绑定原主机，可从服务器行停止。</summary>
    void HideFiles()
    {
        Files?.Hide();
        Files = null;
        openingFiles = Task.CompletedTask;
    }

    /// <summary>只暂停断线服务器的工作区，包括切换页签或主机后仍在后台传输的队列。</summary>
    /// <param name="target">当前连接已失效的执行目标。</param>
    void DisconnectFiles(Target target)
    {
        if (!browsers.TryGetValue(target, out var browser))
            return;
        browser.Disconnect();
        if (ReferenceEquals(Files, browser))
            Files = null;
    }
}
