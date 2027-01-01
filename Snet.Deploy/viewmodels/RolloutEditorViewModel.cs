using System.Globalization;

namespace Snet.Deploy;

/// <summary>按当前项目估算批数，独立编辑所有项目共用的发布策略。</summary>
internal sealed class RolloutEditorViewModel : BindNotify
{
    private const int Minimum = 1;
    private const int Maximum = 12;
    private readonly int targetCount;

    /// <summary>创建本次弹窗的副本，不随列表搜索或翻页改变估算范围。</summary>
    /// <param name="targetCount">当前项目范围的服务器总数。</param>
    /// <param name="parallelLimit">每批最大并发数。</param>
    /// <param name="stopAfterFailure">是否在某批失败后停止后续批次。</param>
    /// <param name="autoCleanBackups">是否在部署成功后清理各服务超额的已登记备份。</param>
    /// <param name="backupRetentionCount">每个服务目录保留的最新备份份数。</param>
    public RolloutEditorViewModel(int targetCount, int parallelLimit, bool stopAfterFailure,
        bool autoCleanBackups = false, int backupRetentionCount = 3)
    {
        this.targetCount = targetCount;
        ParallelLimit = Math.Clamp(parallelLimit, Minimum, Maximum);
        StopAfterFailure = stopAfterFailure;
        LessCommand = new RelayCommand(() => Adjust(-1), () => ParallelLimit > Minimum);
        MoreCommand = new RelayCommand(() => Adjust(1), () => ParallelLimit < Maximum);
        FewerBackupsCommand = new RelayCommand(() => AdjustBackups(-1),
            () => AutoCleanBackups && CanApply && BackupRetentionCount > Minimum);
        MoreBackupsCommand = new RelayCommand(() => AdjustBackups(1),
            () => AutoCleanBackups && CanApply && BackupRetentionCount < Remote.MaximumBackupRetention);
        BackupRetentionCount = Math.Clamp(backupRetentionCount, Minimum, Remote.MaximumBackupRetention);
        AutoCleanBackups = autoCleanBackups;
    }

    /// <summary>本次拟应用的每批最大并发数。</summary>
    public int ParallelLimit
    {
        get => GetProperty(() => ParallelLimit);
        private set => SetProperty(() => ParallelLimit, value);
    }

    /// <summary>当前批次失败后是否停止后续批次。</summary>
    public bool StopAfterFailure
    {
        get => GetProperty(() => StopAfterFailure);
        set => SetProperty(() => StopAfterFailure, value);
    }

    /// <summary>是否在单机或批量部署成功后执行备份清理。关闭时还原上一次有效输入。</summary>
    public bool AutoCleanBackups
    {
        get => GetProperty(() => AutoCleanBackups);
        set
        {
            SetProperty(() => AutoCleanBackups, value);
            BackupRetentionText = BackupRetentionCount.ToString(CultureInfo.InvariantCulture);
        }
    }

    /// <summary>最近一次输入的合法份数，关闭清理也保留该值。</summary>
    public int BackupRetentionCount
    {
        get => GetProperty(() => BackupRetentionCount);
        private set => SetProperty(() => BackupRetentionCount, value);
    }

    /// <summary>允许编辑过程中短暂留空，非法数值不能作为清理策略应用。</summary>
    public string BackupRetentionText
    {
        get => GetProperty(() => BackupRetentionText) ?? "";
        set
        {
            SetProperty(() => BackupRetentionText, value);
            bool valid = int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int count)
                && count is >= Minimum and <= Remote.MaximumBackupRetention;
            if (valid)
                BackupRetentionCount = count;
            CanApply = !AutoCleanBackups || valid;
            FewerBackupsCommand.NotifyCanExecuteChanged();
            MoreBackupsCommand.NotifyCanExecuteChanged();
        }
    }

    /// <summary>仅允许在清理关闭或保留份数合法时确认本次修改。</summary>
    public bool CanApply
    {
        get => GetProperty(() => CanApply);
        private set => SetProperty(() => CanApply, value);
    }

    /// <summary>减少保留份数，清理关闭、输入非法或到达下限时禁用。</summary>
    public IRelayCommand FewerBackupsCommand { get; }

    /// <summary>增加保留份数，清理关闭、输入非法或到达上限时禁用。</summary>
    public IRelayCommand MoreBackupsCommand { get; }

    /// <summary>按步长修改保留份数，与直接键入共用校验和按钮状态。</summary>
    /// <param name="delta">本次增加或减少的份数。</param>
    void AdjustBackups(int delta)
    {
        if (AutoCleanBackups && CanApply)
            BackupRetentionText = Math.Clamp(BackupRetentionCount + delta, Minimum, Remote.MaximumBackupRetention)
                .ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>减少每批并发数，到达下限时禁用。</summary>
    public IRelayCommand LessCommand { get; }

    /// <summary>增加每批并发数，到达上限时禁用。</summary>
    public IRelayCommand MoreCommand { get; }

    /// <summary>按当前项目内的所有服务器估算全部部署需要的批数。</summary>
    public int BatchCount => (targetCount + ParallelLimit - 1) / ParallelLimit;

    /// <summary>当前项目范围及全部部署的批次预估。</summary>
    public string PolicyText => App.Format("TargetsBatchesFormat", targetCount, BatchCount);

    /// <summary>当前编辑的传输策略，取消编辑不影响已生效设置。</summary>
    public DeploymentMode TransferMode
    {
        get => field;
        set
        {
            field = value;
            OnPropertyChanged(nameof(ModeLabel));
        }
    }

    /// <summary>当前模式按钮的本地化标题。</summary>
    public string ModeLabel => ModeText(TransferMode);

    /// <summary>发布单和设置窗口共用的模式名称。</summary>
    /// <param name="mode">本次传输使用的模式。</param>
    /// <returns>当前语言的模式标题。</returns>
    internal static string ModeText(DeploymentMode mode) => mode switch
    {
        DeploymentMode.Full => App.Translate("ReleaseFull"),
        DeploymentMode.Incremental => App.Translate("ReleaseDelta"),
        _ => App.Translate("ReleaseAuto")
    };

    /// <summary>在自动、完整、增量模式间循环。</summary>
    public IRelayCommand ModeCommand => modeCommand ??= new RelayCommand(() => TransferMode = TransferMode switch
    {
        DeploymentMode.Auto => DeploymentMode.Full,
        DeploymentMode.Full => DeploymentMode.Incremental,
        _ => DeploymentMode.Auto
    });

    private IRelayCommand? modeCommand;

    /// <summary>同步步进按钮状态和批次预估，不修改正在执行的任务。</summary>
    /// <param name="delta">本次并发数变化量。</param>
    void Adjust(int delta)
    {
        ParallelLimit = Math.Clamp(ParallelLimit + delta, Minimum, Maximum);
        OnPropertyChanged(nameof(BatchCount));
        OnPropertyChanged(nameof(PolicyText));
        LessCommand.NotifyCanExecuteChanged();
        MoreCommand.NotifyCanExecuteChanged();
    }
}
