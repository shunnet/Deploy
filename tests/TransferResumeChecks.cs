using Snet.Deploy;

/// <summary>以两端独立的本机临时目录运行实际复制逻辑，通过重新打开加密断点模拟软件重启。</summary>
internal sealed class TransferResumeChecks : IProgress<TransferProgress>
{
    readonly List<TransferProgress> changes = [];
    string? interruptAfterRename;

    /// <summary>同步记录进度，可在正式文件出现且进度已满时模拟改名后、删除断点前退出。</summary>
    /// <param name="value">当前传输的累计字节快照。</param>
    public void Report(TransferProgress value)
    {
        changes.Add(value);
        if (interruptAfterRename != null && value.Completed == value.Total && File.Exists(interruptAfterRename))
            throw new TransferPausedException();
    }

    /// <summary>覆盖普通文件、目录树、重名、暂停后的外部变动和主动取消。</summary>
    /// <returns>所有隔离测试完成且临时目录已清理的任务。</returns>
    public static async Task RunAsync()
    {
        var root = Directory.CreateTempSubdirectory("snet-resume-");
        try
        {
            await ResumeAsync(root.CreateSubdirectory("single"), false);
            await ResumeAsync(root.CreateSubdirectory("tree"), true);
            await ResumeAsync(root.CreateSubdirectory("crash-tree"), true, true);
            await CompletePartialAsync(root.CreateSubdirectory("full-part"), false);
            await CompletePartialAsync(root.CreateSubdirectory("damaged-full-part"), true);
            await AfterRenameAsync(root.CreateSubdirectory("crash-renamed"));
            await RejectCommittedEditAsync(root.CreateSubdirectory("edited-tree"), false);
            await RejectCommittedEditAsync(root.CreateSubdirectory("edited-crash-tree"), true);
            Console.WriteLine("OK prewritten crash recovery, full partial verification, rename-before-journal-removal and same-length edits to committed files");
            foreach (bool crash in new[] { false, true })
            {
                foreach (var change in new[] { "add-empty", "add-populated", "remove-empty" })
                    await RejectDirectoryChangeAsync(root.CreateSubdirectory((crash ? "crash-" : "pause-") + change), change, crash);
            }
            Console.WriteLine("OK directory changes rejected before writing after pause and simulated crash");
            foreach (var change in new[] { "source", "part", "missing", "destination", "new-child" })
                await RejectChangeAsync(root.CreateSubdirectory(change), change);
            await CancelAsync(root.CreateSubdirectory("cancel"));
            Console.WriteLine("OK resume from saved fragments, completed children, keep both, changed inputs, damaged prefixes and explicit cancellation");
        }
        finally { root.Delete(true); }
    }

    /// <summary>创建小型随机样本，目录模式中两个同名目标均须保留，测试不依赖文件枚举顺序。</summary>
    /// <param name="root">当前场景独占的临时目录。</param>
    /// <param name="folder">为真时准备两个存在重名冲突的文件。</param>
    /// <returns>指向本机模拟收发两端的全新任务。</returns>
    static async Task<TransferCheckpoint> PrepareAsync(DirectoryInfo root, bool folder)
    {
        var source = root.CreateSubdirectory("本地 资料");
        var destination = root.CreateSubdirectory("接收");
        var first = Path.Combine(source.FullName, "数据.bin");
        var bytes = new byte[512 * 1024 + 37];
        Random.Shared.NextBytes(bytes);
        await File.WriteAllBytesAsync(first, bytes);
        if (folder)
        {
            var nested = source.CreateSubdirectory("子目录");
            Random.Shared.NextBytes(bytes);
            await File.WriteAllBytesAsync(Path.Combine(nested.FullName, "数据.bin"), bytes);
            var existing = destination.CreateSubdirectory(source.Name);
            await File.WriteAllTextAsync(Path.Combine(existing.FullName, "数据.bin"), "original");
            await File.WriteAllTextAsync(Path.Combine(existing.CreateSubdirectory(nested.Name).FullName, "数据.bin"), "original");
        }
        return new TransferCheckpoint
        {
            Source = folder ? source.FullName : first,
            Destination = destination.FullName,
            Folder = folder,
            Verify = folder
        };
    }

    /// <summary>每次为相同的测试身份打开新的存储，不复用传输中的内存记录。</summary>
    /// <param name="root">当前场景专属的临时配置根目录。</param>
    /// <returns>临时目录中的断点存储。</returns>
    static TransferJournal Journal(DirectoryInfo root) =>
        new(new Target { Host = "resume.invalid", User = "tester", Pin = "resume-fixture" }, root.FullName);

    /// <summary>在部分写入后中断，通过全新的存储实例恢复任务，后续仅使用反序列化结果。</summary>
    /// <param name="root">本场景的临时根目录。</param>
    /// <param name="task">首次运行时的传输记录。</param>
    /// <param name="crash">模拟崩溃时不执行额外保存，只依赖写入首字节之前自动保存的计划。</param>
    /// <returns>重启后加载的记录，目录模式已成功提交一个子项。</returns>
    static async Task<TransferCheckpoint> PauseAsync(DirectoryInfo root, TransferCheckpoint task, bool crash = false)
    {
        int calls = 0;
        var options = new TransferOptions(task.Verify, _ =>
        {
            if (task.Files.Values.Any(file => file.TemporaryId != null) &&
                (!task.Folder || task.Files.Values.Any(file => file.Committed != null)) && ++calls == 2)
                throw new TransferPausedException();
            return Task.CompletedTask;
        }, new TransferResumeChecks(), (_, _) => Task.FromResult(task.Folder ? ConflictChoice.KeepBoth : ConflictChoice.Overwrite))
        { Checkpoint = task, Journal = Journal(root) };
        try
        {
            await new TransferBatch(new(), new(), options).RunAsync(task.Source, task.Destination, CancellationToken.None);
            throw new InvalidOperationException("Expected an interrupted copy");
        }
        catch (TransferPausedException) { }

        var part = new FileInfo(PartialPath(task));
        var active = task.Files.Values.Single(file => file.TemporaryId.HasValue);
        long committed = task.Files.Values.Sum(file => file.Committed?.Length ?? 0);
        Require(part.Length > 0 && part.Length < active.Stamp.Length && task.Progress?.Completed == committed + part.Length,
            "pause must record the actual bytes on disk");
        if (!crash)
            Journal(root).Save(task);
        var stored = Journal(root).Load(message => throw new IOException(message)).Single();
        if (crash)
            Require(stored.Planned && stored.Progress?.Completed == 0 && stored.Files.Count == 2 &&
                stored.Files.Values.All(file => file.ReservedId.HasValue && file.TemporaryId == null && file.Committed == null),
                "crash must recover from the initial plan without an in-memory checkpoint");
        return stored;
    }

    /// <summary>定位本记录唯一的未完成分片，不主动猜测目录中的其他文件。</summary>
    /// <param name="task">暂停时保存的任务。</param>
    /// <returns>具体临时文件的本机绝对路径。</returns>
    static string PartialPath(TransferCheckpoint task)
    {
        var store = new TransferStore();
        return task.Files.Values.Where(file => (file.TemporaryId ?? file.ReservedId).HasValue)
            .Select(file => store.PartialPath(file.Path, (file.TemporaryId ?? file.ReservedId)!.Value)).Single(File.Exists);
    }

    /// <summary>重启后的任务仅允许复用保存的重名选择，不得再次弹出冲突提示。</summary>
    /// <param name="task">恢复的完整任务快照。</param>
    /// <param name="journal">提供时验证传输器对预写记录的更新与自动移除。</param>
    /// <returns>使用新收发端执行续传的结果。</returns>
    Task<TransferResult> ContinueAsync(TransferCheckpoint task, TransferJournal? journal = null)
    {
        var options = new TransferOptions(task.Verify, _ => Task.CompletedTask, this,
            (_, _) => throw new InvalidOperationException("Repeated conflict resolution")) { Checkpoint = task, Journal = journal };
        return new TransferBatch(new(), new(), options).RunAsync(task.Source, task.Destination, CancellationToken.None);
    }

    /// <summary>核对真实续传起点、最终文件字节、已完成子项的原件保护和同名编号。</summary>
    /// <param name="root">当前场景的临时目录。</param>
    /// <param name="folder">是否包含已经提交的子文件和重名选择。</param>
    /// <param name="crash">重启后从最初预写的分片标识恢复，忽略丢失的内存进度。</param>
    /// <returns>续传和结果检查全部完成的任务。</returns>
    static async Task ResumeAsync(DirectoryInfo root, bool folder, bool crash = false)
    {
        var task = await PauseAsync(root, await PrepareAsync(root, folder), crash);
        var committed = task.Files.Values.SingleOrDefault(file => File.Exists(file.Path));
        Require(folder == (committed != null), "committed child restored");
        // 持有只读共享句柄，任何重复提交或替换已完成文件的尝试都应失败。
        using var locked = committed == null ? null : File.Open(committed.Path, FileMode.Open, FileAccess.Read, FileShare.Read);
        long offset = new FileInfo(PartialPath(task)).Length + (locked?.Length ?? 0);
        long total = task.Files.Values.Sum(file => file.Stamp.Length);
        if (!crash)
            task.Progress = new(0, total, "stale");
        var run = new TransferResumeChecks();
        var result = await run.ContinueAsync(task, Journal(root));
        Require(result.Completed == (folder ? 2 : 1) && result.Skipped == 0 && run.changes[0].Completed == offset &&
            offset > 0 && run.changes[^1].Completed == total && run.changes[^1].Total == total, "resume starts at actual file length");
        foreach (var (path, file) in task.Files)
        {
            Require(file.TemporaryId == null && Enumerable.SequenceEqual(await File.ReadAllBytesAsync(path), await File.ReadAllBytesAsync(file.Path)),
                "complete and exact resumed output");
            if (folder)
                Require(Path.GetFileName(file.Path) == "数据 (1).bin" &&
                    await File.ReadAllTextAsync(Path.Combine(Path.GetDirectoryName(file.Path)!, "数据.bin")) == "original",
                    "retained both files with original numbered destination");
        }
        Require(!Directory.EnumerateFiles(task.Destination, "*.part", SearchOption.AllDirectories).Any(), "completed fragments removed");
        Require(Journal(root).Load(message => throw new IOException(message)).Count == 0, "completed journal removed");
    }

    /// <summary>模拟所有数据已写入但尚未改名时中断，保证仅在 SHA256 一致时提交完整分片。</summary>
    /// <param name="root">当前场景独占的临时目录。</param>
    /// <param name="damaged">是否破坏末字节以模拟等长内容损坏。</param>
    /// <returns>完整分片验证、提交或保留的断言任务。</returns>
    static async Task CompletePartialAsync(DirectoryInfo root, bool damaged)
    {
        var task = await PauseAsync(root, await PrepareAsync(root, false));
        var fragment = PartialPath(task);
        var output = task.Files.Values.Single().Path;
        var bytes = await File.ReadAllBytesAsync(task.Source);
        if (damaged)
            bytes[^1] ^= 1;
        await File.WriteAllBytesAsync(fragment, bytes);
        var run = new TransferResumeChecks();
        try
        {
            await run.ContinueAsync(task, Journal(root));
            Require(!damaged && run.changes[0].Completed == bytes.Length && !File.Exists(fragment) &&
                Enumerable.SequenceEqual(bytes, await File.ReadAllBytesAsync(output)), "verified full fragment committed");
        }
        catch (IOException) when (damaged)
        {
            Require(!File.Exists(output) && Enumerable.SequenceEqual(bytes, await File.ReadAllBytesAsync(fragment)) &&
                Journal(root).Load(message => throw new IOException(message)).Single().Id == task.Id,
                "damaged full fragment left uncommitted");
        }
    }

    /// <summary>在文件已提交但预写计划未清理时模拟进程中断，重新核验后只能确认完成，不能重复写入。</summary>
    /// <param name="root">本场景临时目录。</param>
    /// <returns>文件保留、进度及断点清理检查任务。</returns>
    static async Task AfterRenameAsync(DirectoryInfo root)
    {
        var task = await PrepareAsync(root, false);
        var output = Path.Combine(task.Destination, Path.GetFileName(task.Source));
        var first = new TransferResumeChecks { interruptAfterRename = output };
        try
        {
            await first.ContinueAsync(task, Journal(root));
            throw new InvalidOperationException("Expected interruption after rename");
        }
        catch (TransferPausedException) { }
        var saved = Journal(root).Load(message => throw new IOException(message)).Single();
        Require(saved.Progress?.Completed == 0 && saved.Files.Values.Single().ReservedId.HasValue &&
            !Directory.EnumerateFiles(task.Destination, "*.part").Any(), "rename completed while prewritten journal remains");
        using var locked = File.Open(output, FileMode.Open, FileAccess.Read, FileShare.Read);
        var run = new TransferResumeChecks();
        var result = await run.ContinueAsync(saved, Journal(root));
        Require(result.Completed == 1 && run.changes[0].Completed == locked.Length && locked.Length > 0 &&
            Enumerable.SequenceEqual(await File.ReadAllBytesAsync(output), await File.ReadAllBytesAsync(saved.Source)) &&
            Journal(root).Load(message => throw new IOException(message)).Count == 0, "already renamed file verified without rewriting");
    }

    /// <summary>模拟已提交文件被等长篡改并还原时间戳，要求在写入剩余分片之前识别内容差异。</summary>
    /// <param name="root">本场景临时目录。</param>
    /// <param name="crash">测试预写计划或显式暂停保存的已提交快照。</param>
    /// <returns>校验失败、保留现场和不误清断点的检查任务。</returns>
    static async Task RejectCommittedEditAsync(DirectoryInfo root, bool crash)
    {
        var task = await PauseAsync(root, await PrepareAsync(root, true), crash);
        var output = task.Files.Values.Single(file => File.Exists(file.Path)).Path;
        var part = PartialPath(task);
        var fragment = await File.ReadAllBytesAsync(part);
        var before = File.GetLastWriteTimeUtc(output);
        var changed = await File.ReadAllBytesAsync(output);
        changed[changed.Length / 2] ^= 1;
        await File.WriteAllBytesAsync(output, changed);
        File.SetLastWriteTimeUtc(output, before);
        try
        {
            await new TransferResumeChecks().ContinueAsync(task, Journal(root));
            throw new InvalidOperationException("Unexpected acceptance of a changed committed file");
        }
        catch (IOException) { }
        Require(File.GetLastWriteTimeUtc(output) == before && Enumerable.SequenceEqual(changed, await File.ReadAllBytesAsync(output)) &&
            Enumerable.SequenceEqual(fragment, await File.ReadAllBytesAsync(part)) &&
            Journal(root).Load(message => throw new IOException(message)).Single().Id == task.Id, "same-length edit rejected, checkpoint kept");
    }

    /// <summary>暂停或意外退出后改变源目录结构，恢复必须在目标端新增目录或继续写入前失败。</summary>
    /// <param name="root">本场景独占的临时目录。</param>
    /// <param name="change">新增空目录、新增带文件目录或删除原空目录。</param>
    /// <param name="crash">为真时只加载开始写入前保存的计划。</param>
    /// <returns>核对接收端目录、已提交文件、分片和断点保留情况的任务。</returns>
    static async Task RejectDirectoryChangeAsync(DirectoryInfo root, string change, bool crash)
    {
        var first = await PrepareAsync(root, true);
        var empty = Directory.CreateDirectory(Path.Combine(first.Source, "原空目录"));
        var task = await PauseAsync(root, first, crash);
        var output = task.Files.Values.Single(file => File.Exists(file.Path)).Path;
        var part = PartialPath(task);
        var committed = await File.ReadAllBytesAsync(output);
        var fragment = await File.ReadAllBytesAsync(part);
        var entries = Directory.EnumerateFileSystemEntries(task.Destination, "*", SearchOption.AllDirectories).ToHashSet(StringComparer.Ordinal);
        Require(entries.Contains(Path.Combine(task.Destination, Path.GetFileName(task.Source), empty.Name)), "empty directory in initial plan");

        if (change == "remove-empty")
            empty.Delete();
        else
        {
            var added = Directory.CreateDirectory(Path.Combine(task.Source, "新增目录"));
            if (change == "add-populated")
                await File.WriteAllTextAsync(Path.Combine(added.FullName, "added.txt"), "new");
        }
        try
        {
            await new TransferResumeChecks().ContinueAsync(task, Journal(root));
            throw new InvalidOperationException("Unexpected acceptance of changed directory tree: " + root.Name);
        }
        catch (IOException) { }
        Require(entries.SetEquals(Directory.EnumerateFileSystemEntries(task.Destination, "*", SearchOption.AllDirectories)),
            "destination entries must not change: " + root.Name);
        Require(Enumerable.SequenceEqual(committed, await File.ReadAllBytesAsync(output)) &&
            Enumerable.SequenceEqual(fragment, await File.ReadAllBytesAsync(part)) &&
            Journal(root).Load(message => throw new IOException(message)).Single().Id == task.Id,
            "committed file, fragment and checkpoint preserved: " + root.Name);
    }

    /// <summary>验证源变化、分片被改写或丢失、已有目标变化、目录出现新文件时均不会误提交。</summary>
    /// <param name="root">本场景独立目录。</param>
    /// <param name="change">暂停后发生的外部变化类型。</param>
    /// <returns>检查拒绝续传及已有文件完整性的任务。</returns>
    static async Task RejectChangeAsync(DirectoryInfo root, string change)
    {
        var first = await PrepareAsync(root, change == "new-child");
        var destination = Path.Combine(first.Destination, Path.GetFileName(first.Source));
        if (change == "destination")
            await File.WriteAllTextAsync(destination, "old");
        var task = await PauseAsync(root, first);
        var part = PartialPath(task);
        var active = task.Files.Values.Single(file => file.TemporaryId.HasValue);
        var bytes = await File.ReadAllBytesAsync(part);
        switch (change)
        {
            case "source": await File.AppendAllTextAsync(task.Source, "changed"); break;
            case "part":
                bytes[bytes.Length / 2] ^= 1;
                await File.WriteAllBytesAsync(part, bytes);
                break;
            case "missing": File.Delete(part); break;
            case "destination": await File.WriteAllTextAsync(destination, "external edit"); break;
            case "new-child": await File.WriteAllTextAsync(Path.Combine(task.Source, "added.txt"), "new"); break;
        }
        try
        {
            await new TransferResumeChecks().ContinueAsync(task);
            throw new InvalidOperationException("Unexpected commit after change: " + change);
        }
        catch (IOException) { }
        Require(change == "destination" ? await File.ReadAllTextAsync(active.Path) == "external edit" : !File.Exists(active.Path),
            "changed destination protected: " + change);
        Require(change == "missing" ? !File.Exists(part) : Enumerable.SequenceEqual(bytes, await File.ReadAllBytesAsync(part)),
            "changed fragment not overwritten: " + change);
    }

    /// <summary>主动取消与暂停的语义不同，已开始的普通传输应清理本任务创建的分片。</summary>
    /// <param name="root">本机隔离目录。</param>
    /// <returns>取消传播和清理断言完成的任务。</returns>
    static async Task CancelAsync(DirectoryInfo root)
    {
        var task = await PrepareAsync(root, false);
        using var cancellation = new CancellationTokenSource();
        int calls = 0;
        var options = new TransferOptions(false, _ =>
        {
            if (task.Files.Values.Any(file => file.TemporaryId.HasValue) && ++calls == 2)
                cancellation.Cancel();
            return Task.CompletedTask;
        }, new TransferResumeChecks(), (_, _) => throw new InvalidOperationException("Unexpected conflict")) { Checkpoint = task };
        try
        {
            await new TransferBatch(new(), new(), options).RunAsync(task.Source, task.Destination, cancellation.Token);
            throw new InvalidOperationException("Expected cancellation");
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        Require(task.Files.Values.Single().TemporaryId == null && !Directory.EnumerateFileSystemEntries(task.Destination).Any(),
            "explicit cancellation cleans incomplete output");
    }

    /// <summary>对当前续传行为做断言，异常仅记录场景名称。</summary>
    /// <param name="condition">本次检查是否通过。</param>
    /// <param name="scenario">失败时显示的检查描述。</param>
    static void Require(bool condition, string scenario)
    {
        if (!condition)
            throw new InvalidOperationException("Transfer resume: " + scenario);
    }
}
