using Renci.SshNet.Common;
using Snet.Deploy;

/// <summary>在离线文件页复现读取超时，核对快照、挂载权限和新会话隔离。</summary>
internal static class DiskRecoveryChecks
{
    /// <summary>只使用内置预览数据，禁止真实连接、挂载和配置写入。</summary>
    /// <param name="require">回归宿主的断言及结果记录入口。</param>
    /// <returns>模拟首次失败、刷新失败及恢复的任务。</returns>
    internal static async Task RunAsync(Action<bool, string> require)
    {
        var timeout = new SshOperationTimeoutException("sensitive-command");
        require(FileBrowserViewModel.RetryDiskRead(timeout) &&
            FileBrowserViewModel.RetryDiskRead(new TimeoutException()) &&
            !FileBrowserViewModel.RetryDiskRead(new OperationCanceledException()) &&
            !FileBrowserViewModel.RetryDiskRead(new InvalidDataException()) &&
            !FileBrowserViewModel.RetryDiskRead(new SshAuthenticationException("denied")),
            "Disk retry excludes cancellation, authentication and malformed data");

        var target = new Target { Host = "preview.invalid", Approved = true, SshVerified = true, Pin = "test" };
        var logs = new List<string>();
        var browser = new FileBrowserViewModel(target, true, new DesktopDialogs(),
            (_, _, _, _) => throw new InvalidOperationException("Unexpected write"),
            (_, message) => logs.Add(message), _ => throw new InvalidOperationException("Unexpected disconnection"));
        browser.ReportDiskFailure(timeout, false);
        require(!browser.DiskCurrent && !browser.DiskStale && browser.DiskStatus.Length > 0 &&
            logs.Count == 1 && !logs[0].Contains("sensitive-command"),
            "Missing first inventory has an actionable status without encrypted or encoded commands");
        await browser.ShowAsync();
        try
        {
            var rows = browser.DiskRows;
            var spare = rows.Single(row => row.Mountable);
            var data = rows.Single(row => row.Label == "/data");
            var path = browser.TargetPath;
            browser.InspectDisk(spare);
            browser.WritableMount = true;
            require(browser.DiskCurrent && browser.Detail == spare && browser.TargetDisk != null,
                "A fresh disk snapshot supports device selection");
            browser.ReportDiskFailure(timeout, true);
            var pending = browser.DiskStatus;
            await browser.SelectDiskCommand.ExecuteAsync(data);
            await browser.DiskCommand.ExecuteAsync("mount");
            require(browser.DiskStale && !browser.DiskCurrent && rows == browser.DiskRows && spare == browser.Detail &&
                !browser.WritableMount && browser.TargetPath == path && browser.TargetDisk == null && browser.DiskRates == "—" &&
                browser.Message.Length == 0 && pending.Length > 0,
                "Stale disk rows stay visible but cannot redirect a transfer or authorize a mount");
            browser.ReportDiskFailure(new TimeoutException(), false);
            require(browser.DiskStatus.Length > 0 && browser.DiskStatus != pending && browser.DiskStale,
                "Exhausted disk retry keeps the last snapshot and requests manual refresh");
            await browser.DiskCommand.ExecuteAsync("refresh");
            require(browser.DiskCurrent && !browser.DiskStale && browser.DiskStatus.Length == 0 &&
                browser.DiskRows != rows && spare.SameDevice(browser.Detail) && !browser.WritableMount,
                "Disk refresh restores live state without inheriting write permission");
        }
        finally { browser.Hide(); }
        require(!browser.DiskCurrent && !browser.DiskStale && browser.DiskRows.Length == 0 && browser.Detail == null,
            "Leaving the disk page clears the previous host's rows and selection");
    }
}
