namespace Snet.Deploy;

/// <summary>通过 Snet 消息队列合批刷新，按主机会话筛选，暂停时保持屏幕和文本选择不变。</summary>
internal sealed partial class MainWindowModel
{
    readonly Queue<(Guid? Server, string Text)> entries = new();
    int length;
    bool follow = true;
    bool filterLog;
    IRelayCommand? followLogCommand;
    IRelayCommand? filterLogCommand;
    IAsyncRelayCommand? saveLogCommand;

    /// <summary>是否跟随最新日志。</summary>
    public bool Follow => follow;

    /// <summary>暂停或恢复日志画面。</summary>
    public string LogFollowHint => follow ? Translate("暂停日志滚动", "Pause log updates") : Translate("继续显示最新日志", "Resume log updates");

    /// <summary>当前的筛选范围及切换提示。</summary>
    public string LogFilterHint => filterLog ? Translate("显示全部日志", "Show all logs") : Translate("只看当前服务器", "Show selected server only");

    /// <summary>显示筛选状态的图标。</summary>
    public string LogFilterIcon => filterLog ? "Filter" : "FilterOutline";

    /// <summary>显示暂停或继续操作的图标。</summary>
    public string LogFollowIcon => follow ? "Pause" : "Play";

    /// <summary>暂停刷新不停止接收；恢复后显示缓冲区中的最新消息。</summary>
    public IRelayCommand FollowLogCommand => followLogCommand ??= new RelayCommand(() =>
    {
        follow = !follow;
        OnPropertyChanged(nameof(Follow));
        OnPropertyChanged(nameof(LogFollowHint));
        OnPropertyChanged(nameof(LogFollowIcon));
        if (follow)
            RefreshActivity();
    });

    /// <summary>只匹配稳定的服务器会话标识，避免同名服务器混淆。</summary>
    public IRelayCommand FilterLogCommand => filterLogCommand ??= new RelayCommand(() =>
    {
        filterLog = !filterLog;
        QueuePreferences();
        OnPropertyChanged(nameof(LogFilterHint));
        OnPropertyChanged(nameof(LogFilterIcon));
        RefreshActivity();
    });

    /// <summary>按当前显示的内容导出日志，限制文件类型以保护程序配置。</summary>
    public IAsyncRelayCommand SaveLogCommand => saveLogCommand ??= new AsyncRelayCommand(() => RunGuardedAsync(async () =>
    {
        var snapshot = Output;
        var file = dialogs.ChooseLog();
        if (file == null)
            return;
        if (Path.GetExtension(file).ToLowerInvariant() is not (".txt" or ".log"))
            throw new IOException(Translate("请选择 .txt 或 .log 文件", "Choose a .txt or .log file"));
        var token = lifetime.Token;
        await Task.Run(() => File.WriteAllTextAsync(file, snapshot, token), token);
    }));

    /// <summary>清空界面和本次会话保存的筛选记录。</summary>
    /// <returns>清空消息队列的任务。</returns>
    async Task ClearLogAsync()
    {
        entries.Clear();
        length = 0;
        Output = "";
        await uiMessage.ClearAsync();
    }

    /// <summary>仅在显示端合并有界日志，保留一条消息的多行内容。</summary>
    void RefreshActivity()
    {
        if (InTray)
            return;
        Output = string.Join(Environment.NewLine, entries.Where(entry => !filterLog ||
            Current != null && entry.Server == Current.SessionId).Select(entry => entry.Text));
    }

    /// <summary>保留最多 24000 个字符，并通过 Snet 控件队列定时更新视图。</summary>
    /// <param name="message">一条运行消息。</param>
    /// <param name="category">日志级别或部署环节。</param>
    /// <param name="target">消息所属的主机会话，全局消息留空。</param>
    void Log(string message, string category = "Info", Target? target = null)
    {
        if (closing)
            return;
        var text = ActivityLog.Format(category, DateTimeOffset.Now, message);
        entries.Enqueue((target?.SessionId, text));
        length += text.Length + Environment.NewLine.Length;
        while (length > ActivityLog.MaximumLength)
            length -= entries.Dequeue().Text.Length + Environment.NewLine.Length;
        _ = uiMessage.ShowAsync(text, withTime: false);
    }
}
