using System.Collections.ObjectModel;

namespace Snet.Deploy;

/// <summary>按冻结计划执行、停止及重试，所有写入和快捷命令须经当前窗口确认。</summary>
internal sealed partial class MaintenanceWindowModel
{
    readonly List<MaintenanceResult> completed = [];
    readonly Queue<string> logLines = new();
    int logLength;
    CancellationTokenSource? active;
    MaintenanceOptions? lastOptions;
    int passed;
    int failed;
    int skipped;
    int canceled;
    int total;
    string progressText = "";

    /// <summary>确认回调获得完整目标及已展开内容，缺失或取消均不执行。</summary>
    internal Func<IReadOnlyList<MaintenanceStep>, MaintenanceOptions, bool>? ConfirmExecution { get; set; }

    /// <summary>由窗口选择本地报告路径。</summary>
    internal Func<string?>? ChooseReport { get; set; }

    /// <summary>是否正在运行、保存或等待确认。</summary>
    public bool Busy
    {
        get => GetProperty(() => Busy);
        private set
        {
            SetProperty(() => Busy, value);
            OnPropertyChanged(nameof(Editable));
            OnPropertyChanged(nameof(CanStop));
            OnPropertyChanged(nameof(CanRetry));
            OnPropertyChanged(nameof(CanExport));
        }
    }

    /// <summary>配置、任务和目标选择仅在空闲时可编辑。</summary>
    public bool Editable => !Busy;

    /// <summary>有可取消的后台操作。</summary>
    public bool CanStop => active is { IsCancellationRequested: false };

    /// <summary>只有明确失败的步骤可以重新计划。</summary>
    public bool CanRetry => Editable && failed > 0 && lastOptions != null;

    /// <summary>仅导出当前会话有详细内容的结果。</summary>
    public bool CanExport => Editable && completed.Count != 0;

    /// <summary>执行或进入运维审核。</summary>
    public IAsyncRelayCommand RunCommand { get; }

    /// <summary>仅重新计划上一次失败的设备和任务。</summary>
    public IAsyncRelayCommand RetryCommand { get; }

    /// <summary>停止派发并取消当前任务。</summary>
    public IRelayCommand StopCommand { get; }

    /// <summary>导出 ZIP 或 XLSX 结果。</summary>
    public IAsyncRelayCommand ExportCommand { get; }

    /// <summary>退出单条详情，恢复跟随本批次的最新日志。</summary>
    public IRelayCommand ShowLogCommand { get; }

    /// <summary>只保留本次会话最近运行批次的逐项结果。</summary>
    public ObservableCollection<MaintenanceResultRow> Results { get; } = [];

    /// <summary>底部的当前选中结果。</summary>
    public MaintenanceResultRow? Selected
    {
        get => GetProperty(() => Selected);
        set
        {
            SetProperty(() => Selected, value);
            OnPropertyChanged(nameof(Detail));
            OnPropertyChanged(nameof(HasSelection));
        }
    }

    /// <summary>当前是否正在查看单条结果。</summary>
    public bool HasSelection => Selected != null;

    /// <summary>默认跟随滚动日志，用户选中时固定显示该项详情。</summary>
    public string Detail => Selected?.Detail ?? string.Join(Environment.NewLine, logLines);

    /// <summary>按完整记录限制滚动日志长度，始终保留原始结果供查看和导出。</summary>
    /// <param name="line">包含时间与高亮级别的执行摘要。</param>
    void AppendLog(string line)
    {
        logLines.Enqueue(line);
        logLength += line.Length + Environment.NewLine.Length;
        while (logLength > ActivityLog.MaximumLength)
            logLength -= logLines.Dequeue().Length + Environment.NewLine.Length;
    }

    /// <summary>批次异常结束时即时提示，保留用户已经打开的单项输出。</summary>
    /// <param name="category">取消或错误对应的日志级别。</param>
    /// <param name="message">不包含命令及认证信息的本地提示。</param>
    void LogInterruption(string category, string message)
    {
        AppendLog(ActivityLog.Format(category, DateTimeOffset.Now, message));
        if (!HasSelection)
            OnPropertyChanged(nameof(Detail));
    }

    /// <summary>已完成和各状态的实时计数。</summary>
    public string ProgressText
    {
        get => progressText;
        private set
        {
            progressText = value;
            OnPropertyChanged(nameof(ProgressText));
        }
    }

    /// <summary>通知执行器取消，窗口等待后台活动和写入全部结束。</summary>
    internal void Cancel()
    {
        if (!CanStop)
            return;
        active!.Cancel();
        OnPropertyChanged(nameof(CanStop));
        Notice = Translate("正在取消，请等待已派发任务返回。", "Canceling. Waiting for active tasks.");
    }

    /// <summary>重试必须重新解析设备关联和资格，只送出失败项，保持其他项的成功结果不被重放。</summary>
    /// <param name="options">上一批次冻结的参数。</param>
    /// <returns>按最新权限重新规划的失败项。</returns>
    IReadOnlyList<MaintenanceStep> RetrySteps(MaintenanceOptions options)
    {
        var failures = completed.Where(row => row.Status == "failed").Select(row => row.Step).ToArray();
        var keys = failures.Select(step => (step.Host.SessionId, step.Task, step.Target.ActivePackageId)).ToHashSet();
        var ids = failures.Select(step => step.Host.SessionId).ToHashSet();
        var plan = engine.Plan(engine.Hosts.Where(host => ids.Contains(host.SessionId)).ToArray(), options);
        return plan.Where(step => keys.Contains((step.Host.SessionId, step.Task, step.Target.ActivePackageId))).ToArray();
    }

    /// <summary>冻结目标与输入，再进行准备和审核，重试也必须经过相同检查。</summary>
    /// <param name="retry">是否只选择上次明确失败的步骤。</param>
    /// <returns>本批次运行与本机汇总写入完成的任务。</returns>
    async Task ExecuteAsync(bool retry)
    {
        if (!Editable || retry && !CanRetry)
            return;
        using var cancellation = new CancellationTokenSource();
        active = cancellation;
        Busy = true;
        bool started = false;
        try
        {
            Notice = Translate("正在准备任务…", "Preparing tasks…");
            var options = retry ? lastOptions! : Capture();
            var steps = retry ? RetrySteps(options) : engine.Plan(Targets.Checked, options);
            if (steps.Count == 0)
                throw new InvalidOperationException(Translate("没有匹配的任务。", "No matching tasks."));
            steps = await engine.PrepareAsync(steps, options, cancellation.Token);
            cancellation.Token.ThrowIfCancellationRequested();
            bool confirm = retry || Targets.HiddenCount > 0 ||
                steps.Any(step => step.SkipReason.Length == 0 && (step.RequiresConfirmation || step.Task == MaintenanceTask.QuickCommand));
            if (confirm && ConfirmExecution?.Invoke(steps, options) != true)
            {
                Notice = Translate("已取消审核，未执行。", "Review canceled. Nothing was run.");
                return;
            }
            cancellation.Token.ThrowIfCancellationRequested();
            HistoryVisible = false;
            lastOptions = options;
            completed.Clear();
            logLines.Clear();
            logLength = 0;
            AppendLog(ActivityLog.Format("Info", DateTimeOffset.Now,
                Translate($"开始执行，共 {steps.Count} 项。", $"Batch started with {steps.Count} steps.")));
            Results.Clear();
            Selected = null;
            total = steps.Count;
            passed = failed = skipped = canceled = 0;
            ProgressText = $"0 / {total}";
            Notice = Translate("任务执行中…", "Running…");
            started = true;
            var progress = new MaintenanceProgress();
            var run = engine.RunAsync(steps, options, progress, cancellation.Token, confirmed: confirm);
            try
            {
                while (!run.IsCompleted)
                {
                    await Task.WhenAny(run, Task.Delay(125));
                    Drain(progress);
                }
                await run;
            }
            finally { Drain(progress); }
            if (!engine.Preview && options.Tasks.Contains(MaintenanceTask.Versions))
                CompareReleases();
            Notice = cancellation.IsCancellationRequested ? Translate("已停止，请核对远程状态。", "Stopped. Check remote state.") :
                Translate("本批次已结束。", "Batch finished.");
        }
        catch (OperationCanceledException)
        {
            Notice = Translate("已取消，请核对已派发的任务。", "Canceled. Review dispatched tasks.");
            if (started)
                LogInterruption("Warn", Notice);
        }
        catch (Exception error)
        {
            Notice = error.Message;
            if (started)
                LogInterruption("Error", Translate("批次中断，请核对已派发的任务。", "Batch interrupted. Review dispatched tasks."));
        }
        finally
        {
            active = null;
            OnPropertyChanged(nameof(CanStop));
            if (started && completed.Count > 0)
            {
                try { await RecordAsync(lastOptions!); }
                catch (Exception error)
                {
                    Notice += Translate(" 本地记录未完整保存 · ", " Local records not fully saved · ") + error.Message;
                }
            }
            Busy = false;
        }
    }

    /// <summary>在所有结果到齐后按包标识比对，界面和两种报告显示相同结论。</summary>
    void CompareReleases()
    {
        var summary = MaintenanceVersion.Compare(completed);
        for (int i = 0; i < completed.Count; i++)
        {
            var item = completed[i];
            if (item.Release == null || item.Status != "success")
                continue;
            var label = summary[item.Step.Target.ActivePackageId];
            bool selected = ReferenceEquals(Results[i], Selected);
            completed[i] = item with { Output = label + "\n" + item.Output };
            Results[i] = new(completed[i]);
            if (selected)
                Selected = Results[i];
        }
    }

    /// <summary>在窗口线程按批接收结果并汇总一次状态，避免重复扫描结果集。</summary>
    /// <param name="progress">本次运行独占的并发队列。</param>
    void Drain(MaintenanceProgress progress)
    {
        int before = completed.Count;
        foreach (var result in progress.Drain())
        {
            completed.Add(result);
            var row = new MaintenanceResultRow(result);
            Results.Add(row);
            AppendLog(row.Summary);
            switch (result.Status)
            {
                case "success": passed++; break;
                case "failed": failed++; break;
                case "skipped": skipped++; break;
                case "canceled": canceled++; break;
            }
        }
        if (before == completed.Count)
            return;
        if (!HasSelection)
            OnPropertyChanged(nameof(Detail));
        ProgressText = $"{completed.Count} / {total}    " +
            MaintenanceSummary.Format(passed, failed, skipped, canceled, completed.Count - passed - failed - skipped - canceled);
    }

    /// <summary>按用户指定路径导出当前结果，导出失败保留当前会话以便重试。</summary>
    /// <returns>导出或取消完成的任务。</returns>
    async Task ExportAsync()
    {
        if (!CanExport)
            return;
        using var cancellation = new CancellationTokenSource();
        active = cancellation;
        Busy = true;
        try
        {
            if (ChooseReport?.Invoke() is not { } path)
                return;
            Notice = Translate("正在导出报告…", "Exporting report…");
            await MaintenanceReport.ExportAsync(path, completed.ToArray(), cancellation.Token);
            Notice = Translate("报告已导出 · ", "Report exported · ") + path;
        }
        catch (OperationCanceledException) { Notice = Translate("已取消导出。", "Export canceled."); }
        catch (Exception error) { Notice = error.Message; }
        finally
        {
            active = null;
            Busy = false;
        }
    }
}
