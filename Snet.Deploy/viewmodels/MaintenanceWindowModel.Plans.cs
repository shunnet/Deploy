namespace Snet.Deploy;

/// <summary>管理命名任务组合及其安全加载，历史记录只在用户打开时读取。</summary>
internal sealed partial class MaintenanceWindowModel
{
    MaintenancePreferences preferences = new();
    MaintenancePlan? plan;
    bool preferencesAvailable;
    readonly List<MaintenanceSummary> previewHistory = [];

    /// <summary>对覆盖、删除方案进行显式确认。</summary>
    internal Func<string, Task<bool>>? ConfirmPlan { get; set; }

    /// <summary>按名称加载方案，窗口刚打开时保持未选。</summary>
    public MaintenancePlan[] Plans => preferences.Plans;

    /// <summary>所选方案，缺失引用时整份拒绝加载，避免退化成运行全部包。</summary>
    public MaintenancePlan? Plan
    {
        get => plan;
        set
        {
            plan = value;
            OnPropertyChanged(nameof(Plan));
            if (value == null || !Editable)
                return;
            var options = value.Options;
            var package = Packages.FirstOrDefault(item => item.Id == options.PackageId);
            var quick = Commands.FirstOrDefault(item => item.Id == options.QuickCommandId);
            if (package == null || quick == null)
            {
                foreach (var item in Tasks)
                    item.Selected = false;
                UpdateFields();
                Notice = Translate("该方案的包或快捷命令已不存在，请重新设置。", "A package or command is missing. Reconfigure the plan.");
                return;
            }
            PlanName = value.Name;
            OnPropertyChanged(nameof(PlanName));
            foreach (var item in Tasks)
                item.Selected = options.Tasks.Contains(item.Task);
            Package = package;
            Command = quick;
            Range = Ranges[value.Range];
            From = LocalTime(options.From);
            To = LocalTime(options.To);
            OnPropertyChanged(nameof(From));
            OnPropertyChanged(nameof(To));
            SetPolicy(options.Concurrency, options.IntervalSeconds, options.TimeoutSeconds, options.StopOnFailure);
            UpdateFields();
            Notice = Translate("已载入方案，请核对勾选的目标设备。", "Plan loaded. Review the selected servers.");
        }
    }

    /// <summary>新建或另存的方案名称。</summary>
    public string PlanName { get; set; } = "";

    /// <summary>保存当前任务组合，排除目标设备与命令原文。</summary>
    public IAsyncRelayCommand SavePlanCommand { get; }

    /// <summary>删除已选择的命名方案。</summary>
    public IAsyncRelayCommand DeletePlanCommand { get; }

    /// <summary>切换运行输出与历史统计视图。</summary>
    public IAsyncRelayCommand HistoryCommand { get; }

    /// <summary>是否显示结果列表。</summary>
    public bool ResultsVisible => !HistoryVisible;

    /// <summary>是否显示本机历史统计。</summary>
    public bool HistoryVisible
    {
        get => GetProperty(() => HistoryVisible);
        private set
        {
            SetProperty(() => HistoryVisible, value);
            OnPropertyChanged(nameof(ResultsVisible));
        }
    }

    /// <summary>历史摘要，最近一次排在前方。</summary>
    public string HistoryText
    {
        get => GetProperty(() => HistoryText);
        private set => SetProperty(() => HistoryText, value);
    }

    /// <summary>首次加载偏好，文件损坏时保留原件，可继续用默认参数执行。</summary>
    /// <returns>后台读取完成的任务。</returns>
    internal async Task LoadAsync()
    {
        if (preferencesAvailable || !Editable)
            return;
        Busy = true;
        try
        {
            if (store != null)
                preferences = await Task.Run(store.Read);
            preferencesAvailable = true;
            OnPropertyChanged(nameof(Plans));
            SetPolicy(preferences.Concurrency, preferences.IntervalSeconds, preferences.TimeoutSeconds, preferences.StopOnFailure);
        }
        catch (Exception error) { Notice = error.Message; }
        finally { Busy = false; }
    }

    /// <summary>刷新策略控件并确保绑定显示最新值。</summary>
    /// <param name="concurrency">并发台数。</param>
    /// <param name="interval">批次间隔秒数。</param>
    /// <param name="timeout">超时秒数。</param>
    /// <param name="stop">失败时停止后续批次。</param>
    void SetPolicy(int concurrency, int interval, int timeout, bool stop)
    {
        Concurrency = concurrency;
        Interval = interval;
        Timeout = timeout;
        StopOnFailure = stop;
        OnPropertyChanged(nameof(Concurrency));
        OnPropertyChanged(nameof(Interval));
        OnPropertyChanged(nameof(Timeout));
        OnPropertyChanged(nameof(StopOnFailure));
    }

    /// <summary>以明确名称增删方案，写入成功后再更新界面列表。</summary>
    /// <param name="remove">删除已选方案或按名称保存。</param>
    /// <returns>确认及保存完成的任务。</returns>
    async Task ChangePlanAsync(bool remove)
    {
        if (!Editable)
            return;
        Busy = true;
        try
        {
            string name = remove ? Plan?.Name ?? "" : PlanName.Trim();
            if (name.Length == 0)
                throw new InvalidOperationException(Translate("请选择方案或输入名称。", "Select a plan or enter its name."));
            var items = Plans.ToList();
            int index = items.FindIndex(item => item.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (index >= 0)
            {
                string action = remove ? Translate("删除方案", "Delete plan") : Translate("覆盖方案", "Replace plan");
                if (ConfirmPlan == null || !await ConfirmPlan(action + " · " + name))
                    return;
                items.RemoveAt(index);
            }
            MaintenancePlan? updated = null;
            if (!remove)
            {
                updated = new(name, Capture(), Array.IndexOf(Ranges, Range));
                updated.Validate();
                items.Add(updated);
            }
            await PersistAsync(preferences with { Plans = [.. items] });
            OnPropertyChanged(nameof(Plans));
            plan = updated;
            OnPropertyChanged(nameof(Plan));
            PlanName = updated?.Name ?? "";
            OnPropertyChanged(nameof(PlanName));
            Notice = remove ? Translate("已删除方案", "Plan deleted") : Translate("已保存方案", "Plan saved");
        }
        catch (Exception error) { Notice = error.Message; }
        finally { Busy = false; }
    }

    /// <summary>在后台写入用户偏好，读取失败时绝不覆盖原配置。</summary>
    /// <param name="next">新偏好快照。</param>
    /// <returns>配置写入完成的任务。</returns>
    async Task PersistAsync(MaintenancePreferences next)
    {
        if (!preferencesAvailable && store != null)
            throw new InvalidOperationException(Translate("运维配置读取失败，未覆盖原件。", "Preferences unavailable. Original left unchanged."));
        next.Validate();
        if (store != null)
            await Task.Run(() => store.Save(next));
        preferences = next;
    }

    /// <summary>记录批次操作参数和结果统计，预览模式只保留内存副本。</summary>
    /// <param name="options">本批次实际使用的执行参数。</param>
    /// <returns>运维记录持久化任务。</returns>
    async Task RecordAsync(MaintenanceOptions options)
    {
        var summary = MaintenanceSummary.Create(completed);
        if (store == null)
        {
            previewHistory.Insert(0, summary);
            if (previewHistory.Count > 100)
                previewHistory.RemoveAt(100);
        }
        else
            await Task.Run(() => store.Append(summary));
        var next = preferences with
        {
            Concurrency = options.Concurrency, IntervalSeconds = options.IntervalSeconds,
            TimeoutSeconds = options.TimeoutSeconds, StopOnFailure = options.StopOnFailure
        };
        if (next != preferences)
            await PersistAsync(next);
    }

    /// <summary>按需读取最近统计，切回结果时不丢失本次输出。</summary>
    /// <returns>历史切换任务。</returns>
    async Task ShowHistoryAsync()
    {
        if (!Editable)
            return;
        if (HistoryVisible)
        {
            HistoryVisible = false;
            return;
        }
        Busy = true;
        try
        {
            MaintenanceSummary[] list = store == null ? [.. previewHistory] : await Task.Run(store.History);
            HistoryText = list.Length == 0 ? Translate("暂无运维历史。", "No maintenance history yet.") :
                string.Join(Environment.NewLine + Environment.NewLine, list.Select(row => row.Description));
            HistoryVisible = true;
        }
        catch (Exception error) { Notice = error.Message; }
        finally { Busy = false; }
    }
}
