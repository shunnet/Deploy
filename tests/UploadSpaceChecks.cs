using Snet.Deploy;

/// <summary>用内存中的多挂载点清单核对上传前容量检查，不建立 SSH 连接。</summary>
internal static class UploadSpaceChecks
{
    /// <summary>覆盖目录合并、只读分区、同盘累计、断点、容量未知、后备格式和取消。</summary>
    /// <returns>所有模拟检查均完成的任务。</returns>
    public static async Task RunAsync()
    {
        var stamp = new TransferStamp(80, DateTime.UnixEpoch);
        var plan = UploadSpace.Plan([
            ("first", new("/data/a", stamp, stamp), null),
            ("second", new("/data/b", stamp, null), stamp with { Length = 60 }),
            ("nested", new("/data/归档 目录/c", stamp, null), null),
            ("committed", new("/data/d", stamp, null) { Committed = stamp }, null),
            ("skipped", new("/data/e", stamp, stamp, true), null)
        ], CancellationToken.None);
        if (plan.Count != 2 || plan["/data"] != 100 || plan["/data/归档 目录"] != 80)
            throw new InvalidOperationException("Upload requirements must count temporary replacements and subtract resumed prefixes.");

        int queries = 0;
        var known = await UploadSpace.CheckAsync(plan, (path, _) =>
        {
            queries++;
            return Status(path == "/data" ? (1UL, 100L, false) : (2UL, 80L, false));
        }, CancellationToken.None);
        if (!known || queries != 2)
            throw new InvalidOperationException("Expected one check per target directory and separate limits for nested partitions.");
        await RejectAsync(plan, (_, _) => Status((1, 150, false)), "/data/归档 目录");
        await RejectAsync(plan, (path, _) => Status(path == "/data" ? null : (2UL, 79L, false)), "/data/归档 目录");
        await RejectAsync(plan, (_, _) => Status((1, 300, true)), "/data");
        if (await UploadSpace.CheckAsync(plan, (_, _) => Status(null), CancellationToken.None))
            throw new InvalidOperationException("Missing free-space data was reported as available.");
        if (UploadSpace.Parse("ff 4096 3") != (255UL, 12288L, false) || UploadSpace.Parse("9 512 0") != (9UL, 0L, false) ||
            UploadSpace.Parse("ff 0 3") != null || UploadSpace.Parse("ff 4096 9223372036854775807") != null ||
            UploadSpace.Parse("unsupported") != null)
            throw new InvalidOperationException("Unexpected stat block conversion or missing value.");
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        try
        {
            await UploadSpace.CheckAsync(plan, (_, _) => throw new InvalidOperationException("Query after cancellation."), cancelled.Token);
            throw new InvalidOperationException("Expected upload space check cancellation.");
        }
        catch (OperationCanceledException) when (cancelled.IsCancellationRequested) { }
        Console.WriteLine("OK upload space per filesystem, nested mounts, read-only, partial, unknown, stat fallback and cancellation");
    }

    /// <summary>生成一次只读文件系统查询的模拟应答。</summary>
    /// <param name="value">标识、容量和只读状态，空值表示查询不可用。</param>
    /// <returns>立即完成的模拟读取。</returns>
    static Task<(ulong Id, long Free, bool ReadOnly)?> Status((ulong Id, long Free, bool ReadOnly)? value) =>
        Task.FromResult(value);

    /// <summary>核对容量不足和只读拒绝信息均包含实际目标目录。</summary>
    /// <param name="plan">每个目录剩余的写入量。</param>
    /// <param name="query">模拟查询操作。</param>
    /// <param name="folder">预期触发拒绝的目录。</param>
    /// <returns>收到预期拒绝时完成的任务。</returns>
    static async Task RejectAsync(Dictionary<string, long> plan,
        Func<string, CancellationToken, Task<(ulong Id, long Free, bool ReadOnly)?>> query, string folder)
    {
        try
        {
            await UploadSpace.CheckAsync(plan, query, CancellationToken.None);
            throw new InvalidOperationException("Upload preflight failed to reject " + folder);
        }
        catch (IOException error) when (error.Message.Contains(folder, StringComparison.Ordinal)) { }
    }
}
