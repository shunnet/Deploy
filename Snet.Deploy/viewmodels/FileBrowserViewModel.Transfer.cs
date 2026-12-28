using System.Collections.ObjectModel;
using System.Diagnostics;

namespace Snet.Deploy;

/// <summary>单服务器队列，传输开始时锁定本批来源、目标、校验选项和重名策略。</summary>
internal sealed partial class FileBrowserViewModel
{
    volatile bool pause;
    CancellationTokenSource? pauseSignal;
    CancellationTokenSource? transfer;
    readonly Stopwatch elapsed = new();
    string activeDestination = "";
    bool adding;

    /// <summary>本次会话的文件与目录，以及上次暂停的上传和下载。</summary>
    public ObservableCollection<TransferRowViewModel> Queue { get; } = [];

    /// <summary>选择文件、选择目录、清空、暂停、继续与停止。</summary>
    public IRelayCommand<string> QueueCommand { get; }

    /// <summary>开始上传等待中的文件与目录。</summary>
    public IAsyncRelayCommand UploadCommand { get; }

    /// <summary>从队列移除记录，失败时通过专用按钮重试。</summary>
    public IRelayCommand<TransferRowViewModel> RemoveCommand { get; }

    /// <summary>对新上传或下载的临时文件进行 SHA256 回读校验。</summary>
    public bool Verify
    {
        get => GetProperty(() => Verify);
        set => SetProperty(() => Verify, value);
    }

    /// <summary>当前传输的速度和预计剩余时间，仅更新当前行。</summary>
    public string Speed
    {
        get => GetProperty(() => Speed) ?? "";
        private set => SetProperty(() => Speed, value);
    }

    /// <summary>队列是否占用服务器写入通道。</summary>
    public bool Running => transfer != null;

    /// <summary>已请求暂停，正在等待写入完成并保存断点。</summary>
    public bool Paused => pause;

    /// <summary>运行中的传输只能发起一次暂停请求。</summary>
    public bool CanPause => Running && !Paused;

    /// <summary>文件列表已就绪且没有其他写入时允许继续。</summary>
    public bool CanResume => Ready && Editable;

    /// <summary>是否存在可继续的原始批次。</summary>
    public bool HasPaused => Queue.Any(row => row.Paused);

    /// <summary>队列非活动状态下允许更改来源。</summary>
    public bool Editable => !Running && !adding;

    /// <summary>只上传等待中的任务，已完成项不会因再次点击而重复提交。</summary>
    public bool CanUpload => Ready && !adding && Queue.Any(row => row.State == "waiting" && row.LocalDestination == null);

    /// <summary>传输时始终显示本批次开始时的目标。</summary>
    public string TargetPath => Running ? activeDestination : Destination;

    /// <summary>处理队列工具按钮。</summary>
    /// <param name="action">按钮操作标识。</param>
    void ManageQueue(string? action)
    {
        try
        {
            if (Running)
            {
                if (action == "cancel")
                    transfer?.Cancel();
                if (action == "pause")
                    RequestPause();
                return;
            }
            if (!visible || !Editable)
                return;
            switch (action)
            {
                case "files": _ = AddAsync(dialogs.PickFiles()); break;
                case "folders": _ = AddAsync(dialogs.PickFolders()); break;
                case "clear":
                    foreach (var row in Queue.ToArray())
                    {
                        ForgetCheckpoint(row);
                        Queue.Remove(row);
                    }
                    UpdateActions();
                    break;
                case "resume": _ = ResumeSavedAsync(); break;
                case "verify": Verify = !Verify; break;
            }
        }
        catch (Exception ex) { Report(ex.Message); }
    }

    /// <summary>从系统选择器或拖放接收多选文件和目录，在后台读取顶层元数据。</summary>
    /// <param name="paths">选择的本地绝对路径数组。</param>
    /// <returns>队列更新任务。</returns>
    internal async Task AddAsync(string[] paths)
    {
        if (!visible || !Editable || paths.Length == 0)
            return;
        adding = true;
        OnPropertyChanged(nameof(Editable));
        UpdateActions();
        try
        {
            var known = Queue.Where(row => row.LocalDestination == null && row.State is "waiting" or "failed" or "cancelled" or "paused")
                .Select(row => row.Source).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var result = await Task.Run(() =>
            {
                var rows = new List<(string Path, bool Folder, long? Size)>();
                foreach (var path in paths)
                {
                    var full = TransferStore.LocalPath(path);
                    if (!known.Add(full))
                        continue;
                    TransferStore.RejectLinks(full);
                    var attributes = File.GetAttributes(full);
                    if (Path.GetFileName(full).Length == 0 || attributes.HasFlag(FileAttributes.ReparsePoint))
                        throw new IOException(Translate("请选择普通文件或文件夹，不能上传驱动器根目录或链接。", "Choose a file or folder. Drive roots and links are not supported."));
                    bool folder = attributes.HasFlag(FileAttributes.Directory);
                    rows.Add((full, folder, folder ? null : new FileInfo(full).Length));
                }
                return rows;
            });
            if (!MatchesServer)
                return;
            foreach (var row in result)
                Queue.Add(new(row.Path, row.Folder, row.Size) { UploadedDirectory = history.FindUpload(row.Path) });
        }
        catch (Exception ex) { Report(ex.Message); }
        finally
        {
            adding = false;
            OnPropertyChanged(nameof(Editable));
            UpdateActions();
        }
    }

    /// <summary>移除单个任务，不删除任何文件。</summary>
    /// <param name="row">待移除记录。</param>
    void Remove(TransferRowViewModel? row)
    {
        if (row != null && Editable && Queue.Contains(row))
        {
            try { ForgetCheckpoint(row); }
            catch (Exception ex) { Report(ex.Message); return; }
            Queue.Remove(row);
            UpdateActions();
        }
    }

    /// <summary>仅点击有上传记录的队列行时定位目录，下载或未上传的行不发起网络请求。</summary>
    /// <param name="row">被点击的上传项。</param>
    /// <returns>定位任务，目录不再存在时保持当前视图。</returns>
    internal Task LocateUploadAsync(TransferRowViewModel row)
    {
        if (!visible || !Queue.Contains(row) || row.LocalDestination != null)
            return Task.CompletedTask;
        var path = history.FindUpload(row.Source) ?? row.UploadedDirectory;
        return path == null ? Task.CompletedTask : LocateAsync(path);
    }

    /// <summary>仅在远端写入成功后记录目标，文件夹定位到保留顶层名称的目录。</summary>
    /// <param name="row">刚刚完成的队列项。</param>
    /// <param name="destination">本批次选择的上传根目录。</param>
    /// <param name="result">传输服务返回的已提交和跳过统计。</param>
    internal void RememberUpload(TransferRowViewModel row, string destination, TransferResult result)
    {
        if (row.LocalDestination != null || result.Completed == 0 && result.Skipped > 0)
            return;
        var directory = row.Folder ? RemotePath.Child(destination, row.Name) : destination;
        history.RecordUpload(row.Source, directory);
        row.UploadedDirectory = directory;
    }

    /// <summary>处理队列菜单，禁止活动期间调整传输顺序。</summary>
    /// <param name="row">当前任务。</param>
    /// <param name="action">菜单命令标识。</param>
    /// <returns>操作或单项传输完成的任务。</returns>
    internal async Task QueueActionAsync(TransferRowViewModel row, string action)
    {
        if (!visible || !Queue.Contains(row))
            return;
        try
        {
            if (action == "copy")
                await desktop.CopyAsync(row.Source);
            if (action == "pause" && row.CanPause)
                RequestPause();
            if (action == "reveal" && !preview)
            {
                var path = TransferStore.LocalPath(row.LocalDestination ?? row.Source);
                using var process = Process.Start(new ProcessStartInfo(Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"))
                {
                    Arguments = (row.LocalDestination == null ? "/select," : "") + "\"" + path + "\"",
                    UseShellExecute = false
                });
            }
            if (!Editable)
                return;
            switch (action)
            {
                case "top": Queue.Move(Queue.IndexOf(row), 0); break;
                case "remove": Remove(row); break;
                case "send" when row.CanSend: await RunQueueAsync([row], Destination); break;
                case "resume": await ResumeSavedAsync(row); break;
            }
        }
        catch (Exception ex) { Report(ex.Message); }
    }

    /// <summary>重试单个失败的上传或下载。</summary>
    /// <param name="row">原始队列项。</param>
    /// <returns>本次传输任务。</returns>
    internal Task RetryAsync(TransferRowViewModel row) =>
        row.Retryable && Queue.Contains(row) && row.RetryDestination is { } destination
            ? RunQueueAsync([row], destination) : Task.CompletedTask;

    /// <summary>固化队列快照，排除历史记录和下载任务。</summary>
    /// <returns>当前上传批次。</returns>
    Task StartAsync() => RunQueueAsync(Queue.Where(row => row.State == "waiting" && row.LocalDestination == null).ToArray(), Destination);

    /// <summary>排队处理项目。每个项目独立报告失败，取消会中断本批次。</summary>
    /// <param name="rows">待处理的顶层路径。</param>
    /// <param name="destination">已选择的目标目录。</param>
    /// <returns>本批次传输完成及目录刷新任务。</returns>
    async Task RunQueueAsync(TransferRowViewModel[] rows, string destination)
    {
        if (!Ready || !Editable || rows.Length == 0 || !MatchesServer)
            return;
        if (preview)
        {
            Message = Translate("离线演示，不执行实际传输。", "Offline preview. No files transferred.");
            return;
        }
        using var source = new CancellationTokenSource();
        using var signal = new CancellationTokenSource();
        pauseSignal = signal;
        transfer = source;
        activeDestination = destination;
        var batch = CreateBatch(rows, destination);
        bool newBatch = !rows[0].Paused;
        int started = 0;
        Message = "";
        UpdateTransfer();
        ConflictChoice? remembered = null;
        async Task<ConflictChoice> ResolveAsync(string path, CancellationToken token)
        {
            if (remembered.HasValue)
                return remembered.Value;
            return await dispatcher.InvokeAsync(() =>
            {
                token.ThrowIfCancellationRequested();
                if (!visible)
                {
                    log(target, Translate("目标重名，请回到文件页重试并确认。", "Name conflict. Return to Files and retry to confirm."));
                    return ConflictChoice.Cancel;
                }
                var result = dialogs.Resolve(path);
                if (result.ApplyAll)
                    remembered = result.Choice;
                return result.Choice;
            });
        }
        try
        {
            await operate(target, "传输中", async token =>
            {
                await using var service = new FileTransfer(target);
                if (rows[0].LocalDestination != null && !Queue.Contains(rows[0]))
                    Queue.Insert(0, rows[0]);
                if (newBatch)
                {
                    // 首项也预存。关闭请求会同时取消操作，仍需保存整批后再退出。
                    await Task.Run(() =>
                    {
                        foreach (var item in batch)
                        {
                            if (token.IsCancellationRequested && !pause)
                                token.ThrowIfCancellationRequested();
                            journal.Save(item);
                        }
                    });
                }
                int failed = 0;
                for (int index = 0; index < rows.Length; index++)
                {
                    if (pause)
                        return await SavePausedAsync(rows, batch, index);
                    token.ThrowIfCancellationRequested();
                    var row = rows[index];
                    var checkpoint = batch[index];
                    var recovering = checkpoint.Planned;
                    bool verify = checkpoint.Verify || !newBatch;
                    started = index + 1;
                    // 只有重新验证完原断点、写入新计划后，才能确认哪些分片尚未创建。
                    checkpoint.InFlight = false;
                    row.Begin(destination);
                    elapsed.Restart();
                    Speed = recovering ? Translate("核对断点…", "Checking progress…") : "";
                    long? initialBytes = null;
                    var progress = new Progress<TransferProgress>(value =>
                    {
                        if (row.State != "running" || source != transfer || pause)
                            return;
                        row.Update("running", value: value);
                        initialBytes ??= value.Completed;
                        var rate = (value.Completed - initialBytes.Value) / Math.Max(0.1, elapsed.Elapsed.TotalSeconds);
                        if (value.Total == value.Completed && verify)
                            Speed = Translate("正在校验…", "Verifying…");
                        else if (rate > 0)
                        {
                            var seconds = Math.Ceiling((value.Total - value.Completed) / rate);
                            Speed = SizeText((long)rate) + "/s · " + Translate($"剩余 {seconds:0} 秒", $"{seconds:0}s left");
                        }
                    });
                    var options = new TransferOptions(verify, WaitAsync, progress, ResolveAsync)
                    {
                        Checkpoint = checkpoint,
                        Journal = journal,
                        PauseToken = signal.Token,
                        PauseRequested = () => pause
                    };
                    try
                    {
                        var summary = row.LocalDestination == null
                            ? await service.UploadAsync(row.Source, destination, options, token)
                            : await service.DownloadAsync(row.Source, destination, options, token);
                        var state = summary.Skipped == 0 ? "done" : summary.Completed == 0 ? "skipped" : "partial";
                        row.Update(state, summary.Summary);
                        checkpoints.Remove(row);
                        log(target, summary.Summary);
                        try { RememberUpload(row, destination, summary); }
                        catch (InvalidDataException error) { log(target, error.Message); }
                    }
                    catch (Exception ex) when (ex is TransferPausedException || pause)
                    {
                        return await SavePausedAsync(rows, batch, index);
                    }
                    catch (Exception ex) when (ex is OperationCanceledException || token.IsCancellationRequested)
                    {
                        source.Cancel();
                        if (checkpoint.Files.Values.Any(file => file.TemporaryId != null ||
                            recovering && !checkpoint.InFlight && file.ReservedId != null && file.Committed == null))
                            await SavePausedAsync(rows, batch, index);
                        else
                        {
                            row.Update("cancelled");
                            try { ForgetCheckpoint(row, checkpoint); }
                            catch (Exception error) { Report(error.Message); }
                        }
                        throw;
                    }
                    catch (Exception ex)
                    {
                        Report(row.Name + " · " + ex.Message);
                        if (service.ConnectionLost || checkpoints.ContainsKey(row) ||
                            checkpoint.Files.Values.Any(file => file.TemporaryId != null))
                        {
                            await SavePausedAsync(rows, batch, index);
                            if (service.ConnectionLost)
                                disconnected(target);
                            throw;
                        }
                        failed++;
                        row.Update("failed", ex.Message);
                        try { ForgetCheckpoint(row, checkpoint); }
                        catch (Exception error) { Report(error.Message); }
                    }
                }
                if (failed > 0)
                    throw new IOException(Translate($"{failed} 项传输失败，可逐项重试。", $"{failed} transfers failed. Retry individual items."));
                return Translate("传输结束", "Transfer finished") + " · " + destination;
            }, source.Token);
        }
        catch (Exception ex) { Report(ex.Message); }
        finally
        {
            if (newBatch && started < rows.Length)
            {
                var unused = batch.Where((_, index) => index >= started && !rows[index].Paused).ToArray();
                try
                {
                    if (unused.Length > 0)
                        await Task.Run(() =>
                        {
                            foreach (var item in unused)
                                journal.Remove(item.Id);
                        });
                }
                catch (Exception error) { Report(error.Message); }
            }
            pause = false;
            pauseSignal = null;
            transfer = null;
            elapsed.Reset();
            Speed = "";
            UpdateTransfer();
            if (rows[0].LocalDestination == null)
                SaveHistory();
        }
        if (visible && rows[0].LocalDestination == null && MatchesServer && listing != null && read == null)
        {
            var selected = Selected?.Path;
            var location = CurrentPath;
            var detail = Message;
            await ReadAsync(CurrentPath);
            if (visible && read == null && CurrentPath == location)
            {
                Selected = Entries.FirstOrDefault(entry => entry.Path == selected);
                if (Message == "")
                    Message = detail;
            }
        }
    }

    /// <summary>在文件或块边界退出传输，等待流关闭后再保存断点。</summary>
    /// <param name="token">传输取消令牌。</param>
    /// <returns>未请求暂停时立即完成。</returns>
    Task WaitAsync(CancellationToken token)
    {
        if (pause)
            throw new TransferPausedException();
        token.ThrowIfCancellationRequested();
        return Task.CompletedTask;
    }

    /// <summary>点击暂停或关闭工作台时，通知传输线程在安全边界保存分片。</summary>
    internal void RequestPause()
    {
        if (!CanPause)
            return;
        pause = true;
        pauseSignal?.Cancel();
        elapsed.Stop();
        Speed = Translate("正在保存断点…", "Saving progress…");
        OnPropertyChanged(nameof(Paused));
        OnPropertyChanged(nameof(CanPause));
    }

    /// <summary>同步底部动作、目标路径和队列可编辑状态。</summary>
    void UpdateTransfer()
    {
        OnPropertyChanged(nameof(Running));
        OnPropertyChanged(nameof(Editable));
        OnPropertyChanged(nameof(Paused));
        OnPropertyChanged(nameof(CanPause));
        OnPropertyChanged(nameof(TargetPath));
        UpdateActions();
    }
}
