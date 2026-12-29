using Snet.Deploy;

/// <summary>通过离线工作区和隔离的本机传输验证文件页断线行为。</summary>
internal static class FileDisconnectChecks
{
    /// <summary>切走文件页后模拟主机掉线，另一台主机及原队列都应保留。</summary>
    /// <param name="require">回归宿主的断言入口。</param>
    /// <returns>文件页和传输恢复检查任务。</returns>
    internal static async Task RunAsync(Action<bool, string> require)
    {
        var first = CreateBrowser("first.invalid");
        var second = CreateBrowser("second.invalid");
        try
        {
            await first.ShowAsync();
            var rows = first.Queue.ToArray();
            rows[0].MarkPaused("/data", new TransferProgress(12, 24, "part.bin"));
            first.MenuEntry = first.Entries.First();
            first.Hide();
            await second.ShowAsync();
            var otherDisks = second.DiskRows;
            first.Server.SshVerified = false;
            first.Disconnect();
            await first.ShowAsync();
            await first.BrowseAsync("/data");
            require(!first.Ready && !first.CanResume && first.MenuEntry == null && first.CurrentPath.Length == 0 &&
                first.Entries.Length == 0 && first.DiskRows.Length == 0 && second.DiskRows == otherDisks && second.Ready,
                "Background disconnect invalidates only its own file and disk snapshots until SSH is verified");
            first.Server.SshVerified = true;
            await first.ShowAsync();
            require(first.Ready && first.CanResume && first.DiskCurrent && first.Queue.SequenceEqual(rows) &&
                rows[0].Paused && rows[0].RetryDestination == "/data" && rows[0].Percent == 50 && !first.Running,
                "Reopening the disk page retains the queue, original destination and progress without replaying transfers");
        }
        finally
        {
            first.Hide();
            second.Hide();
        }
        await CheckPartialAsync(require);
    }

    /// <summary>创建禁止网络和写入操作的预览工作区。</summary>
    /// <param name="host">预览服务器名称。</param>
    /// <returns>已模拟核验连接的文件页。</returns>
    static FileBrowserViewModel CreateBrowser(string host) =>
        new(new Target { Host = host, SshVerified = true, Approved = true, Pin = "test" }, true, new DesktopDialogs(),
            (_, _, _, _) => throw new InvalidOperationException("Unexpected transfer"), (_, _) => { },
            _ => throw new InvalidOperationException("Unexpected disconnect"));

    /// <summary>复制一个块后模拟断线，同时发出暂停和取消，手动继续后逐字节核对最终文件。</summary>
    /// <param name="require">回归宿主的断言入口。</param>
    /// <returns>本地分片保留和恢复验证任务。</returns>
    static async Task CheckPartialAsync(Action<bool, string> require)
    {
        var root = Directory.CreateTempSubdirectory("snet-disconnect-");
        try
        {
            var source = Path.Combine(root.FullName, "sample.bin");
            var destination = root.CreateSubdirectory("receiver").FullName;
            var bytes = new byte[256 * 1024 + 7];
            Random.Shared.NextBytes(bytes);
            await File.WriteAllBytesAsync(source, bytes);
            var item = new TransferCheckpoint { Source = source, Destination = destination, Verify = true };
            using var interrupt = new CancellationTokenSource();
            var blocks = 0;
            var paused = false;
            var options = new TransferOptions(true, _ =>
            {
                if (item.Files.Values.Any(file => file.TemporaryId.HasValue) && ++blocks == 2)
                {
                    paused = true;
                    interrupt.Cancel();
                }
                return Task.CompletedTask;
            }, new Progress<TransferProgress>(), (_, _) => throw new InvalidOperationException("Unexpected conflict"))
            { Checkpoint = item, PauseRequested = () => paused };
            try { await new TransferBatch(new(), new(), options).RunAsync(source, destination, interrupt.Token); }
            catch (OperationCanceledException) when (interrupt.IsCancellationRequested) { }
            require(paused && item.Files.Values.Single().TemporaryId.HasValue &&
                item.Progress is { Completed: > 0 } partial && partial.Completed < bytes.Length,
                "Disconnect during a write retains the partial file instead of treating it as an explicit cancellation");
            var resume = options with { PauseRequested = null, WaitWhilePaused = _ => Task.CompletedTask };
            await new TransferBatch(new(), new(), resume).RunAsync(source, destination, CancellationToken.None);
            require((await File.ReadAllBytesAsync(Path.Combine(destination, "sample.bin"))).SequenceEqual(bytes),
                "Manual resume after disconnect verifies the partial and restores the original bytes");
        }
        finally { root.Delete(true); }
    }
}
