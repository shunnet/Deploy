using Snet.Deploy;

/// <summary>离线验证托盘图标优先级、任务身份、传输进度与通知合并，禁止建立真实 SSH 连接。</summary>
internal static class TrayTaskChecks
{
    /// <summary>执行托盘任务相关回归。</summary>
    /// <param name="check">测试宿主断言入口。</param>
    /// <returns>部署包归属与传输记录检查完成的任务。</returns>
    internal static async Task RunAsync(Action<bool, string> check)
    {
        check(TrayStatus.Create(4, 0, 0, 0, 0).Indicator == TrayIndicator.Idle &&
            TrayStatus.Create(4, 3, 0, 0, 0).Indicator == TrayIndicator.Online &&
            TrayStatus.Create(4, 3, 0, 1, 0).Indicator == TrayIndicator.Transfer &&
            TrayStatus.Create(4, 3, 1, 1, 0).Indicator == TrayIndicator.Deploying &&
            TrayStatus.Create(4, 3, 1, 1, 1).Indicator == TrayIndicator.Error,
            "Tray icon prioritizes errors, deployments, transfers, online and idle");
        CheckNotices(check);
        CheckUpload(check);
        await CheckTransferAsync(check);
        await CheckPackageAsync(check);
    }

    /// <summary>新包开始前不复用上一包进度，速度与剩余时间仅由有效的远程确认生成。</summary>
    /// <param name="check">测试宿主断言入口。</param>
    static void CheckUpload(Action<bool, string> check)
    {
        var upload = new UploadProgress();
        check(TrayTaskInfo.DescribeUpload(null) == (null, "", "") && TrayTaskInfo.DescribeUpload(upload).Percent == null,
            "Tray omits unknown ZIP lengths outside the upload stage");
        upload.Begin(8192);
        check(TrayTaskInfo.DescribeUpload(upload) == (0, "0 B / 8 KiB", ""),
            "A fresh ZIP starts at zero without a guessed transfer rate");
        upload.Acknowledge(4096);
        upload.Acknowledge(1024);
        var progress = TrayTaskInfo.DescribeUpload(upload);
        check(progress.Percent == 50 && progress.Size == "4 KiB / 8 KiB" && progress.Speed.Contains("/s") &&
            FileBrowserViewModel.TransferSpeed(4096, 8192, 1024).StartsWith("1 KiB/s", StringComparison.Ordinal) &&
            FileBrowserViewModel.TransferSpeed(4096, 8192, 1024).Contains('4'),
            "Tray displays acknowledged ZIP bytes, speed and ETA without regressing on reordered replies");
        upload.Acknowledge(8192);
        check(TrayTaskInfo.DescribeUpload(upload).Percent == 99, "The final acknowledgment alone does not report deployment success");
    }

    /// <summary>连接抖动、重复通知、开关及多机合并均使用会话键区分。</summary>
    /// <param name="check">测试宿主断言入口。</param>
    static void CheckNotices(Action<bool, string> check)
    {
        var server = new Target { Name = "Demo", Host = "not-disclosed", LastDeploymentError = "private-error" };
        var second = server with { SessionId = Guid.NewGuid() };
        var settings = new TrayPreferences();
        var batch = new TrayNoticeBatch();
        batch.Add(server, TrayNoticeKind.Disconnect, settings);
        batch.Add(server, TrayNoticeKind.Reconnect, settings);
        batch.Add(server, TrayNoticeKind.Reconnect, settings);
        check(batch.Take(settings) is { Kind: TrayNoticeKind.Reconnect } restored &&
            restored.Message.Contains("Demo") && !restored.Message.Contains(server.Host) && batch.Take(settings) == null,
            "A recovered connection replaces its pending disconnect, without replay or exposing the host");
        batch.Add(server, TrayNoticeKind.DeploymentFailure, settings);
        batch.Add(server, TrayNoticeKind.DeploymentFailure, settings);
        batch.Add(second, TrayNoticeKind.DeploymentFailure, settings);
        batch.Add(server, TrayNoticeKind.Transfer, settings);
        check(batch.Take(settings) is { Kind: TrayNoticeKind.DeploymentFailure } result &&
            result.Message.StartsWith("2 ", StringComparison.Ordinal) && result.Message.Split('\n').Length == 2 &&
            !result.Message.Contains(server.LastDeploymentError),
            "Distinct sessions sharing a name are counted once per kind without forwarding remote errors");
        check(!batch.Add(server, TrayNoticeKind.Transfer, settings with { NotifyTransfer = false }) &&
            !batch.Add(server, TrayNoticeKind.DeploymentSuccess, settings with { Notifications = false }) &&
            batch.Add(server, TrayNoticeKind.DeploymentSuccess, settings) &&
            batch.Take(settings with { NotifyDeploymentSuccess = false }) == null && batch.Take(settings) == null,
            "Tray preferences apply before enqueue and before delivery");
    }

    /// <summary>只创建内存队列，验证原行身份、目录进度、暂停和未知总量。</summary>
    /// <param name="check">测试宿主断言入口。</param>
    /// <returns>临时取消源释放后的任务。</returns>
    static async Task CheckTransferAsync(Action<bool, string> check)
    {
        var host = new Target { Name = "Local preview", Host = "127.0.0.1", SshVerified = true };
        var browser = new FileBrowserViewModel(host, true, new DesktopDialogs(),
            (_, _, _, _) => throw new InvalidOperationException("Unexpected network operation"), (_, _) => { }, _ => { });
        var row = new TransferRowViewModel(@"D:\private\media", true);
        await using var current = new UiCancellation();
        await using var next = new UiCancellation();
        row.Begin("/data");
        check(browser.DescribeTransfer(row, current, false) is { Percent: null, CanPause: true, CanCancel: true },
            "Transfer preflight never fabricates a percentage");
        row.Update("running", value: new TransferProgress(2048, 8192, "frame.dat"));
        var task = browser.DescribeTransfer(row, current, false);
        check(task is { Percent: 25, Name: "media / frame.dat", Size: "2 KiB / 8 KiB" } &&
            task.MatchesTransfer(host, current, row) && !task.MatchesTransfer(host with { }, current, row) &&
            !task.MatchesTransfer(host, next, row) && !task.MatchesTransfer(host, current, new TransferRowViewModel(row.Source, true)),
            "Tray transfer retains real byte counts and rejects replaced server, batch and row identities");
        UiCancellation.Request(current);
        row.MarkPaused("/data", null);
        check(!task.MatchesTransfer(host, current, row) &&
            browser.DescribeTransfer(row, null, true) is { Percent: 25, CanResume: true, CanCancel: false, CanPause: false, Speed: "" },
            "Cancellation invalidates old actions while paused transfers retain their acknowledged progress");
    }

    /// <summary>绑定顺序与选中项不同，缺失来源应准确关联当前预检的包，并在联网前终止。</summary>
    /// <param name="check">测试宿主断言入口。</param>
    /// <returns>缺失来源的预检结束任务。</returns>
    static async Task CheckPackageAsync(Action<bool, string> check)
    {
        var server = new Target
        {
            Name = "Offline", Project = "Demo", Host = "127.0.0.1", Entry = "Demo.dll",
            Source = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".zip")
        };
        var selected = PackageProfile.From(server, "Selected");
        var first = PackageProfile.From(server with { Service = "first", Folder = "/opt/snet/first" }, "First");
        server = server with { ActivePackageId = selected.Id, PackageIds = [first.Id, selected.Id] };
        var observed = new List<string>();
        try
        {
            await PackageRollout.RunTrackedAsync(server, [selected, first],
                (_, _, _, _) => throw new Exception("Unexpected runtime check"),
                _ => throw new Exception("Unexpected build"), (_, _) => { }, _ => { }, null, 0, null, default, observed.Add);
            throw new Exception("Expected missing source");
        }
        catch (InvalidOperationException error) when (error.Message.Contains(first.Name))
        {
            check(observed.SequenceEqual([first.Name]), "Tray tracks the actual package even before preflight fails");
        }
    }
}
