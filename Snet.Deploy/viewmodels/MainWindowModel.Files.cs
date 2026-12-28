using System.Runtime.CompilerServices;

namespace Snet.Deploy;

/// <summary>文件页复用主机验证、单机互斥、停止和关闭流程。</summary>
internal sealed partial class MainWindowModel
{
    readonly ConditionalWeakTable<Target, FileBrowserViewModel> browsers = new();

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
        Files = browsers.GetValue(target, server => new FileBrowserViewModel(server, preview, dialogs,
            (host, state, run, token) => RunOperationAsync(host, state, run,
                host.State is "已部署" or "预检通过" ? host.State : "已连接", token),
            (host, message) => Log(host.Name + " · " + message, "SFTP", host),
            MarkDisconnected));
        _ = RunGuardedAsync(Files.ShowAsync);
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
    }
}
