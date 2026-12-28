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
    public RolloutEditorViewModel(int targetCount, int parallelLimit, bool stopAfterFailure)
    {
        this.targetCount = targetCount;
        ParallelLimit = Math.Clamp(parallelLimit, Minimum, Maximum);
        StopAfterFailure = stopAfterFailure;
        LessCommand = new RelayCommand(() => Adjust(-1), () => ParallelLimit > Minimum);
        MoreCommand = new RelayCommand(() => Adjust(1), () => ParallelLimit < Maximum);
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

    /// <summary>减少每批并发数，到达下限时禁用。</summary>
    public IRelayCommand LessCommand { get; }

    /// <summary>增加每批并发数，到达上限时禁用。</summary>
    public IRelayCommand MoreCommand { get; }

    /// <summary>按当前项目内的所有服务器估算全部部署需要的批数。</summary>
    public int BatchCount => (targetCount + ParallelLimit - 1) / ParallelLimit;

    /// <summary>当前项目范围及全部部署的批次预估。</summary>
    public string PolicyText => Translate($"当前范围 {targetCount} 台    ·    预计 {BatchCount} 批",
        $"{targetCount} targets    ·    {BatchCount} batches");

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
