namespace Snet.Deploy;

/// <summary>管理本机加密断点。仅显式继续原任务时才允许读写对应服务器上的分片。</summary>
internal sealed partial class FileBrowserViewModel
{
    readonly TransferJournal journal;
    readonly Dictionary<TransferRowViewModel, TransferCheckpoint> checkpoints = [];
    Task? restore;

    /// <summary>首次进入已连接服务器时恢复任务，不在界面线程执行解密或读写分片。</summary>
    /// <returns>已恢复上次暂停任务的队列。</returns>
    async Task LoadPausedAsync()
    {
        var warnings = new List<string>();
        try
        {
            var saved = await Task.Run(() => journal.Load(warnings.Add));
            if (!MatchesServer)
                return;
            foreach (var item in saved)
            {
                var row = new TransferRowViewModel(item.Source, item.Folder, item.Progress?.Total,
                    item.Download ? item.Destination : null)
                {
                    UploadedDirectory = item.Download ? null : history.FindUpload(item.Source)
                };
                row.MarkPaused(item.Destination, item.InFlight ? null : item.Progress);
                checkpoints.Add(row, item);
                Queue.Add(row);
                if (Queue.Count % 64 == 0)
                    await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Background);
            }
            if (saved.Count > 0)
                log(target, Translate($"已找回 {saved.Count} 个暂停任务，点击继续可从断点恢复。",
                    $"Restored {saved.Count} paused transfers. Choose Resume to continue."));
            foreach (var warning in warnings.Distinct())
                log(target, warning);
        }
        catch (Exception ex) { log(target, ex.Message); }
    }

    /// <summary>复用文件页已有连接恢复意外退出的进度显示，不在此阶段写入文件或信任上次的百分比。</summary>
    /// <param name="browser">已连接的目录会话。</param>
    /// <param name="token">切换主机或关闭文件页的令牌。</param>
    /// <returns>已尽可能恢复中断任务显示进度的任务。</returns>
    async Task MeasureInterruptedAsync(RemoteFiles browser, CancellationToken token)
    {
        foreach (var (row, item) in checkpoints.Where(pair => pair.Value.InFlight && pair.Key.Paused).ToArray())
        {
            token.ThrowIfCancellationRequested();
            try
            {
                var progress = await browser.MeasureAsync(item, token);
                if (!token.IsCancellationRequested && row.Paused && Queue.Contains(row))
                {
                    row.MarkPaused(item.Destination, progress);
                    item.Progress = progress;
                    item.InFlight = false;
                }
            }
            catch (Exception ex) when (!token.IsCancellationRequested)
            {
                log(target, Translate("未能读取断点长度，继续时将重新检查。", "Could not read progress. Resume will recheck it.") + " " + ex.Message);
            }
        }
    }

    /// <summary>行内继续只处理指定项，底栏继续按原顺序恢复最早的一批。</summary>
    /// <param name="selected">请求继续的单行，底栏按钮传空。</param>
    /// <returns>传输结束、再次暂停或取消时完成。</returns>
    Task ResumeSavedAsync(TransferRowViewModel? selected = null)
    {
        var first = selected ?? Queue.FirstOrDefault(row => row.Paused);
        if (!CanResume || first is not { Paused: true } || !Queue.Contains(first))
            return Task.CompletedTask;
        if (preview)
        {
            Message = Translate("离线演示，不执行实际传输。", "Offline preview. No files transferred.");
            return Task.CompletedTask;
        }
        if (!checkpoints.TryGetValue(first, out var saved))
            return Task.CompletedTask;
        TransferRowViewModel[] batch = selected != null ? [first] : Queue.Where(row => row.Paused &&
            checkpoints.TryGetValue(row, out var item) && item.BatchId == saved.BatchId &&
            item.Destination == saved.Destination && item.Download == saved.Download && item.Verify == saved.Verify)
            .OrderBy(row => checkpoints[row].Order).ToArray();
        return RunQueueAsync(batch, saved.Destination);
    }

    /// <summary>冻结批次来源、原目标和 SHA256 选项，再次暂停沿用原任务编号。</summary>
    /// <param name="rows">同一次提交的任务快照。</param>
    /// <param name="destination">锁定的接收根目录。</param>
    /// <returns>与队列快照顺序一致的恢复信息。</returns>
    TransferCheckpoint[] CreateBatch(TransferRowViewModel[] rows, string destination)
    {
        var batch = Guid.NewGuid();
        return rows.Select((row, index) => checkpoints.TryGetValue(row, out var saved) ? saved :
            new TransferCheckpoint
            {
                Source = row.Source,
                Destination = destination,
                Download = row.LocalDestination != null,
                Folder = row.Folder,
                Verify = Verify,
                Order = index,
                BatchId = batch
            }).ToArray();
    }

    /// <summary>流关闭后更新当前项断点。后续项已在批次开始时持久化，无需再次加密和写盘。</summary>
    /// <param name="rows">本次运行的队列快照。</param>
    /// <param name="batch">各行对应的恢复信息。</param>
    /// <param name="start">本次需要保存的第一项。</param>
    /// <returns>成功保存后的说明。写入失败时保留内存记录并提示用户。</returns>
    async Task<string> SavePausedAsync(TransferRowViewModel[] rows, TransferCheckpoint[] batch, int start)
    {
        for (int index = start; index < rows.Length; index++)
        {
            var item = batch[index];
            item.InFlight = false;
            checkpoints[rows[index]] = item;
            rows[index].MarkPaused(item.Destination, item.Progress);
        }
        try
        {
            await Task.Run(() => journal.Save(batch[start]));
        }
        catch (Exception ex)
        {
            var reason = Translate("断点保存失败，请勿退出。检查 config 目录权限和可用空间。",
                "Could not save progress. Keep the app open and check config permissions and free space.");
            Report(reason + " " + ex.Message);
            throw new IOException(reason, ex);
        }
        var message = Translate("传输已暂停，断点已保存。", "Transfer paused. Progress saved.");
        if (!target.SshVerified)
            log(target, message + Translate("重新连接后可手动继续。", " Resume manually after reconnecting."));
        return message;
    }

    /// <summary>完成或主动移除时清理本机续传记录，不通过记录删除源文件或正式目标。</summary>
    /// <param name="row">需要释放的队列项。</param>
    /// <param name="current">运行中的新任务还未进入暂停列表，使用其原始标识清理。</param>
    /// <returns>移除本地记录后才清理内存索引。</returns>
    async Task ForgetCheckpointAsync(TransferRowViewModel row, TransferCheckpoint current)
    {
        await Task.Run(() => journal.Remove(current.Id));
        checkpoints.Remove(row);
    }
}
