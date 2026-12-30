using MaterialDesignThemes.Wpf;

namespace Snet.Deploy;

/// <summary>一个本地文件、完整目录树或单文件下载任务。</summary>
/// <param name="path">发送方完整路径。</param>
/// <param name="folder">是否为本地目录。</param>
/// <param name="size">已知普通文件大小，目录在预检后更新。</param>
/// <param name="localDestination">仅下载时指定的本地目录。</param>
internal sealed class TransferRowViewModel(string path, bool folder, long? size = null, string? localDestination = null) : BindNotify
{
    TransferProgress? progress;
    string? detail;

    /// <summary>发送端路径。</summary>
    public string Source { get; } = path;

    /// <summary>目录传输保留顶层名称。</summary>
    public bool Folder { get; } = folder;

    /// <summary>下载时用户确认的保存目录。</summary>
    public string? LocalDestination { get; } = localDestination;

    /// <summary>同一服务器的最后成功上传目录，下载、跳过或失败均不新增记录。</summary>
    public string? UploadedDirectory
    {
        get => GetProperty(() => UploadedDirectory);
        set
        {
            SetProperty(() => UploadedDirectory, value);
            OnPropertyChanged(nameof(HasLocation));
        }
    }

    /// <summary>是否可从队列定位到上次上传位置。</summary>
    public bool HasLocation => UploadedDirectory != null;

    /// <summary>断点续传和失败重试始终使用首次启动时锁定的目标目录。</summary>
    public string? RetryDestination { get; private set; }

    /// <summary>保存本次启动的目标，用于显示和重试。</summary>
    /// <param name="destination">本次传输的目标目录。</param>
    public void Begin(string destination)
    {
        RetryDestination = destination;
        Update("running");
    }

    /// <summary>从持久化断点或本次暂停的最后一次进度还原队列行，继续时保留原目标。</summary>
    /// <param name="destination">首次开始传输时选择的目标目录。</param>
    /// <param name="saved">保存的断点，空值保留已有进度，尚未开始的条目仅显示暂停状态。</param>
    internal void MarkPaused(string destination, TransferProgress? saved)
    {
        RetryDestination = destination;
        progress = saved ?? progress;
        Update("paused", progress?.Name);
    }

    /// <summary>队列显示名称。</summary>
    public string Name => Path.GetFileName(Source);

    /// <summary>显示传输方向和文件类型。</summary>
    public PackIconKind Icon => LocalDestination != null ? PackIconKind.DownloadOutline :
        Folder ? PackIconKind.FolderOutline : PackIconKind.FileDocumentOutline;

    /// <summary>队列内部状态，保持与语言无关。</summary>
    public string State { get; private set; } = "waiting";

    /// <summary>是否可单独重试。</summary>
    public bool Retryable => State is "failed" or "cancelled";

    /// <summary>仅当前正在传输的条目允许发起暂停。</summary>
    public bool CanPause => State == "running";

    /// <summary>暂停的条目通过继续命令使用原目录恢复传输。</summary>
    public bool Paused => State == "paused";

    /// <summary>在继续操作前显示原先选择的目标，避免用户误以为会传至当前目录。</summary>
    public string ResumeHint => Paused ? Translate("继续传输到原目录", "Resume to original destination") + "\n" + RetryDestination : "";

    /// <summary>右键立即上传不适用于下载记录、当前条目或已保存的断点。</summary>
    public bool CanSend => LocalDestination == null && !CanPause && !Paused;

    /// <summary>文件大小或目录类型。</summary>
    public string Size => (progress?.Total ?? size) is { } length ? FileBrowserViewModel.SizeText(length) : Translate("文件夹", "Folder");

    /// <summary>当前传输进度百分比。</summary>
    public double Percent => progress is { Total: > 0 } value ? Math.Clamp(value.Completed * 100d / value.Total, 0, 100) : 0;

    /// <summary>与进度环一致的最近一次整行传输快照，尚未收到进度时为空。</summary>
    internal TransferProgress? Progress => progress;

    /// <summary>活动和暂停行均保留实际进度环，预检和结束状态只显示文字。</summary>
    public bool ShowProgress => (CanPause || Paused) && progress != null;

    /// <summary>本地化状态或实时进度。</summary>
    public string Status => State switch
    {
        "skipped" => Translate("已跳过", "Skipped"),
        "partial" => Translate("部分跳过", "Partial"),
        "done" => Translate("已完成", "Done"),
        "failed" => Translate("失败", "Failed"),
        "cancelled" => Translate("已取消", "Cancelled"),
        "running" when progress == null => Translate("预检中", "Checking"),
        "paused" when progress == null => Translate("已暂停", "Paused"),
        "running" or "paused" => $"{Percent:0}%",
        _ => Translate("等待中", "Queued")
    };

    /// <summary>悬停时显示源路径、当前文件、最终摘要或具体错误。</summary>
    public string Detail => RetryDestination == null ? Source :
        (Paused ? Translate("已暂停，继续时使用原目标目录。", "Paused. Resume uses the original destination.") + "\n" : "") +
        $"{Source} → {RetryDestination}" + (detail == null ? "" : "\n" + detail);

    /// <summary>更新传输状态，保留已统计的目录大小。</summary>
    /// <param name="state">新的队列状态。</param>
    /// <param name="detail">可选的日志详情。</param>
    /// <param name="value">正在传输的字节数。</param>
    public void Update(string state, string? detail = null, TransferProgress? value = null)
    {
        if (state == "running" && CanPause && progress != null && value != null)
        {
            // 同一行传输时不反复刷新所有按钮、图标和布局绑定。
            var previous = progress;
            bool descriptionChanged = this.detail != (detail ?? value.Name);
            progress = value;
            this.detail = detail ?? value.Name;
            if (descriptionChanged)
                OnPropertyChanged(nameof(Detail));
            if (previous.Total != value.Total)
                OnPropertyChanged(nameof(Size));
            if (previous.Total != value.Total || previous.Completed != value.Completed)
            {
                OnPropertyChanged(nameof(Percent));
                OnPropertyChanged(nameof(Status));
            }
            return;
        }
        if (state == "running")
            progress = value;
        State = state;
        this.detail = detail ?? value?.Name;
        Refresh();
    }

    /// <summary>更新当前行文本、状态和图标。</summary>
    public void Refresh() => OnPropertyChanged(string.Empty);
}
