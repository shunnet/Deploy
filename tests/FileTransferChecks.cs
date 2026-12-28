using Snet.Deploy;

/// <summary>用两个隔离目录和本机环回断连模拟验证传输流程，不访问外部主机或用户配置。</summary>
internal sealed class FileTransferChecks : IProgress<TransferProgress>
{
    private readonly List<TransferProgress> changes = [];

    /// <summary>同步记录收到的进度快照，不使用应用程序的 UI 调度器。</summary>
    /// <param name="value">已传输字节、总字节和当前条目。</param>
    public void Report(TransferProgress value) => changes.Add(value);

    /// <summary>验证目录、同名处理、暂停、取消和临时文件清理，退出时只删除本次临时目录。</summary>
    /// <returns>所有离线传输检查完成的任务。</returns>
    public static async Task RunAsync()
    {
        var root = Directory.CreateTempSubdirectory("snet-file-transfer-");
        try
        {
            var folder = root.CreateSubdirectory("资料");
            var nested = folder.CreateSubdirectory("images").CreateSubdirectory("第 1 组");
            var emptyPath = nested.CreateSubdirectory("empty").FullName;
            var source = Path.Combine(folder.FullName, "demo.bin");
            var bytes = new byte[256 * 1024 + 17];
            Random.Shared.NextBytes(bytes);
            await File.WriteAllBytesAsync(source, bytes);
            await File.WriteAllBytesAsync(Path.Combine(nested.FullName, ".empty"), []);
            var destination = root.CreateSubdirectory("destination").FullName;
            var file = Path.Combine(destination, "资料", "demo.bin");
            var progress = new FileTransferChecks();
            var options = new TransferOptions(true, _ => Task.CompletedTask, progress, (_, _) => throw new Exception("Unexpected conflict"));
            var result = await CopyAsync(folder.FullName, destination, options);
            Require(result is { Completed: 2, Skipped: 0 } && result.Summary.Contains("资料"), "completed files include zero-byte files");
            Require(Directory.Exists(Path.Combine(destination, "资料", "images", "第 1 组", "empty")), "empty and nested folders");
            Require(new FileInfo(Path.Combine(destination, "资料", "images", "第 1 组", ".empty")).Length == 0, "empty file");
            Require(Enumerable.SequenceEqual(bytes, await File.ReadAllBytesAsync(file)), "round trip and SHA256");
            Require(progress.changes[0].Completed == 0 && progress.changes[^1].Total == bytes.Length &&
                progress.changes[^1].Completed == bytes.Length, "aggregate progress");
            var empty = await CopyAsync(emptyPath, destination, options);
            Require(empty is { Completed: 0, Skipped: 0 } && Directory.Exists(Path.Combine(destination, "empty")), "empty folder is not skipped");
            await ConflictsAsync(folder.FullName, destination, source, file, options);
            await CancelAsync(source, destination, options);
            await RejectAsync(source, destination, options);
            await ConnectionAsync(source, destination, options);
            Console.WriteLine("OK file transfer tree, empty folders, progress, conflicts, pause, cancellation, disconnect and cleanup");
        }
        finally
        {
            root.Delete(true);
        }
    }

    /// <summary>验证合并时跳过、保留两份、取消、覆盖和目标被第三方修改的情况。</summary>
    /// <param name="folder">包含多层目录的源文件夹。</param>
    /// <param name="destination">测试接收目录。</param>
    /// <param name="source">源文件绝对路径。</param>
    /// <param name="file">目标中原有的同名文件。</param>
    /// <param name="options">默认启用校验的交互配置。</param>
    /// <returns>全部同名策略通过时完成的任务。</returns>
    private static async Task ConflictsAsync(string folder, string destination, string source, string file, TransferOptions options)
    {
        await File.WriteAllTextAsync(file, "existing");
        await File.WriteAllTextAsync(Path.Combine(folder, "demo (1).bin"), "sibling");
        await CopyAsync(folder, destination, options with { ResolveConflict = (_, _) => Task.FromResult(ConflictChoice.KeepBoth) });
        Require(await File.ReadAllTextAsync(file) == "existing" &&
            await File.ReadAllTextAsync(Path.Combine(destination, "资料", "demo (1).bin")) == "sibling" &&
            new FileInfo(Path.Combine(destination, "资料", "demo (2).bin")).Length == new FileInfo(source).Length, "keep both and sibling");
        var parent = Path.GetDirectoryName(file)!;
        var skip = options with { ResolveConflict = (_, _) => Task.FromResult(ConflictChoice.Skip) };
        var single = await CopyAsync(source, parent, skip);
        Require(single is { Completed: 0, Skipped: 1 } && await File.ReadAllTextAsync(file) == "existing", "skip single file");
        var all = await CopyAsync(folder, destination, skip);
        Require(all is { Completed: 0, Skipped: 3 }, "skip all files in folder");
        await File.WriteAllTextAsync(Path.Combine(folder, "new.txt"), "new file");
        var partial = await CopyAsync(folder, destination, skip);
        Require(partial is { Completed: 1, Skipped: 3 } && await File.ReadAllTextAsync(Path.Combine(parent, "new.txt")) == "new file",
            "partial skip in folder");
        await ThrowsAsync<OperationCanceledException>(() => CopyAsync(source, parent,
            options with { ResolveConflict = (_, _) => Task.FromResult(ConflictChoice.Cancel) }));
        var changed = options with
        {
            ResolveConflict = async (path, token) =>
            {
                await File.WriteAllTextAsync(path, "changed while selecting", token);
                return ConflictChoice.Overwrite;
            }
        };
        await ThrowsAsync<IOException>(() => CopyAsync(source, parent, changed));
        Require(await File.ReadAllTextAsync(file) == "changed while selecting" && !Directory.EnumerateFiles(parent, "*.part").Any(),
            "refuse changed target and remove temporary file");
        await CopyAsync(source, parent, options with { Verify = false, ResolveConflict = (_, _) => Task.FromResult(ConflictChoice.Overwrite) });
        Require(Enumerable.SequenceEqual(await File.ReadAllBytesAsync(file), await File.ReadAllBytesAsync(source)), "confirmed overwrite");
    }

    /// <summary>在第一块写入后挂起，验证取消能唤醒等待且不残留临时文件。</summary>
    /// <param name="source">至少两块内容的测试文件。</param>
    /// <param name="destination">测试接收目录。</param>
    /// <param name="options">未设置暂停的初始配置。</param>
    /// <returns>暂停和清理验证完成的任务。</returns>
    private static async Task CancelAsync(string source, string destination, TransferOptions options)
    {
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var paused = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int blocks = 0;
        options = options with
        {
            WaitWhilePaused = async token =>
            {
                if (Directory.EnumerateFiles(destination, "*.part").Any() && ++blocks == 2)
                {
                    paused.SetResult();
                    await Task.Delay(Timeout.Infinite, token);
                }
            }
        };
        var copy = CopyAsync(source, destination, options, cancellation.Token);
        await paused.Task.WaitAsync(cancellation.Token);
        Require(!copy.IsCompleted && Directory.EnumerateFiles(destination, "*.part").Count() == 1, "paused between blocks");
        cancellation.Cancel();
        await ThrowsAsync<OperationCanceledException>(() => copy);
        Require(!Directory.EnumerateFiles(destination).Any(), "cancelled write cleanup");
        await ThrowsAsync<OperationCanceledException>(() => CopyAsync(source, destination, options, cancellation.Token));
    }

    /// <summary>无连接凭据、越界名称和系统保留名称必须在实际读写前拒绝。</summary>
    /// <param name="source">源测试文件。</param>
    /// <param name="destination">本机临时接收目录。</param>
    /// <param name="options">不允许出现意外冲突的配置。</param>
    /// <returns>全部非法输入被拒绝时完成的任务。</returns>
    private static async Task RejectAsync(string source, string destination, TransferOptions options)
    {
        using var unverified = new FileTransfer(new Target { Host = "preview.invalid" });
        await ThrowsAsync<InvalidOperationException>(() => unverified.UploadAsync(source, "/tmp/test", options, CancellationToken.None));
        await ThrowsAsync<InvalidOperationException>(() => unverified.DownloadAsync("/tmp/test", destination, options, CancellationToken.None));
        Require(!unverified.ConnectionLost, "local trust checks do not indicate a lost connection");
        foreach (string name in new[] { "..", "../test", @"dir\file", "AUX.log", "nul", "COM1.txt", "a:b", "x.", "x " })
            await ThrowsAsync<InvalidDataException>(() => Task.FromResult(new TransferStore().Child(destination, name)));
        await ThrowsAsync<IOException>(() => new TransferStore().CheckSpaceAsync(destination, long.MaxValue, CancellationToken.None));
    }

    /// <summary>本机模拟建立连接时立即断开，验证未连接检查、取消、断连标记和禁止隐式重连。</summary>
    /// <param name="source">本地测试文件。</param>
    /// <param name="destination">本地下载目录。</param>
    /// <param name="options">未设置暂停和冲突确认的测试配置。</param>
    /// <returns>连接分类与幂等释放检查完成的任务。</returns>
    private static async Task ConnectionAsync(string source, string destination, TransferOptions options)
    {
        using var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        var server = new Target
        {
            Host = "127.0.0.1", Port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port,
            SshVerified = true, Approved = true, Pin = "fixture"
        };
        await using var transfer = new FileTransfer(server);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await ThrowsAsync<OperationCanceledException>(() => transfer.UploadAsync(source, "/tmp", options, new CancellationToken(true)));
        await ThrowsAsync<InvalidDataException>(() => transfer.UploadAsync(source, "relative", options, timeout.Token));
        Require(!transfer.ConnectionLost && !listener.Pending(), "cancelled and invalid input do not open a session");
        var pending = transfer.UploadAsync(source, "/tmp", options, timeout.Token);
        using (var socket = await listener.AcceptTcpClientAsync(timeout.Token))
            socket.Close();
        try { await pending; }
        catch (Exception ex) when (ex is Renci.SshNet.Common.SshConnectionException or IOException or System.Net.Sockets.SocketException)
        {
            Require(transfer.ConnectionLost, "handshake disconnected");
        }
        Require(transfer.ConnectionLost, "failed connection remains marked");
        await ThrowsAsync<IOException>(() => transfer.DownloadAsync("/tmp/test", destination, options, timeout.Token));
        Require(!listener.Pending(), "no implicit reconnect on the next item");
        await transfer.DisposeAsync();
        await ThrowsAsync<ObjectDisposedException>(() => transfer.UploadAsync(source, "/tmp", options, timeout.Token));
    }

    /// <summary>复用生产的目录预检、流式复制和提交逻辑，收发端均指向临时目录。</summary>
    /// <param name="source">发送端路径。</param>
    /// <param name="destination">接收端文件夹。</param>
    /// <param name="options">当前场景的交互配置。</param>
    /// <param name="token">中断当前模拟任务的令牌。</param>
    /// <returns>实际执行的文件传输任务。</returns>
    private static Task<TransferResult> CopyAsync(string source, string destination, TransferOptions options, CancellationToken token = default) =>
        new TransferBatch(new(), new(), options).RunAsync(source, destination, token);

    /// <summary>断言指定操作抛出预期异常。</summary>
    /// <typeparam name="T">需要捕获的异常类型。</typeparam>
    /// <param name="action">测试的异步操作。</param>
    /// <returns>捕获预期异常时完成的任务。</returns>
    private static async Task ThrowsAsync<T>(Func<Task> action) where T : Exception
    {
        try { await action(); }
        catch (T) { return; }
        throw new InvalidOperationException("Expected " + typeof(T).Name);
    }

    /// <summary>使用不含用户数据的场景名提示断言失败。</summary>
    /// <param name="condition">测试条件。</param>
    /// <param name="scenario">测试场景。</param>
    private static void Require(bool condition, string scenario)
    {
        if (!condition)
            throw new InvalidOperationException("Transfer: " + scenario);
    }
}
