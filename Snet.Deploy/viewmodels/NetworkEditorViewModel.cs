namespace Snet.Deploy;

/// <summary>单次网卡快照的编辑副本，切换接口时丢弃未确认的输入。</summary>
internal sealed class NetworkEditorViewModel : BindNotify
{
    private readonly Func<NetworkEditorViewModel, string, string, Task> submit;
    private string? editing;
    private Func<string>? localError;

    /// <summary>创建网卡列表，刷新优先恢复上次所选接口，其次定位当前 SSH 网卡。</summary>
    /// <param name="snapshot">当前真实或离线模拟快照。</param>
    /// <param name="preferred">上次所选接口名称。</param>
    /// <param name="receipts">各接口最近一次修改后的本机校验记录。</param>
    /// <param name="submit">通过宿主复核目标并确认执行。</param>
    public NetworkEditorViewModel(NetworkSnapshot snapshot, string? preferred,
        IReadOnlyDictionary<string, NetworkReceipt> receipts, Func<NetworkEditorViewModel, string, string, Task> submit)
    {
        Snapshot = snapshot;
        this.submit = submit;
        Devices = snapshot.Adapters.Select(item => new NetworkDeviceViewModel(snapshot, item, receipts.GetValueOrDefault(item.Name)))
            .OrderByDescending(item => item.IsSsh).ToArray();
        Selected = Devices.FirstOrDefault(item => item.Info.Name == preferred) ?? Devices.First();
        AddCommand = new RelayCommand(() => Begin(""));
        EditCommand = new RelayCommand<NetworkAddressRow>(row =>
        {
            if (row is { Editable: true } && Selected.Rows.Contains(row))
                Begin(row.Address);
        });
        RemoveCommand = new AsyncRelayCommand<NetworkAddressRow>(row => row is { Editable: true } && Selected.Rows.Contains(row)
            ? SubmitAsync(row.Address, "") : Task.CompletedTask);
        ApplyCommand = new AsyncRelayCommand(() => editing == null ? Task.CompletedTask : SubmitAsync(editing, $"{Ip.Trim()}/{Prefix.Trim()}"));
        CancelCommand = new RelayCommand(Cancel);
    }

    /// <summary>编辑操作对应的原始数据和配置版本。</summary>
    internal NetworkSnapshot Snapshot { get; }

    /// <summary>所有接口，包含无地址和断开的接口。</summary>
    public NetworkDeviceViewModel[] Devices { get; }

    /// <summary>当前显示详情的接口。</summary>
    public NetworkDeviceViewModel Selected
    {
        get => GetProperty(() => Selected)!;
        set
        {
            if (value != null && Devices.Contains(value) && SetProperty(() => Selected, value))
                Cancel();
        }
    }

    /// <summary>待提交的 IPv4，不含掩码。</summary>
    public string Ip
    {
        get => GetProperty(() => Ip) ?? "";
        set => SetProperty(() => Ip, value);
    }

    /// <summary>子网前缀的文本副本，保留非法输入供用户纠正。</summary>
    public string Prefix
    {
        get => GetProperty(() => Prefix) ?? "";
        set => SetProperty(() => Prefix, value);
    }

    /// <summary>是否已打开内联修改区域。</summary>
    public bool Editing => editing != null;

    /// <summary>内联编辑用途。</summary>
    public string EditLabel => editing == "" ? App.Translate("AddStaticAddressAction") : App.Translate("EditStaticIPv4");

    /// <summary>当前快照的校验结果或离线预览提示。</summary>
    public string Error
    {
        get => GetProperty(() => Error) ?? "";
        private set => SetProperty(() => Error, value);
    }

    /// <summary>保留失败时的本地校验上下文，切换语言时不对后续尚未提交的输入重新校验。</summary>
    /// <param name="resolve">仅读取当前快照和原始参数的本地提示生成函数，传空清除错误。</param>
    internal void SetLocalError(Func<string>? resolve)
    {
        string message = resolve?.Invoke() ?? "";
        localError = message.Length == 0 ? null : resolve;
        Error = message;
    }

    /// <summary>刷新当前编辑器及网卡的本地文案，保留选中项、地址输入和编辑状态。</summary>
    internal void Relocalize()
    {
        OnPropertyChanged(nameof(EditLabel));
        if (localError != null)
            Error = localError();
        foreach (var device in Devices)
            device.Relocalize();
    }

    /// <summary>添加一个新地址。</summary>
    public IRelayCommand AddCommand { get; }

    /// <summary>编辑选定的固定地址。</summary>
    public IRelayCommand<NetworkAddressRow> EditCommand { get; }

    /// <summary>经确认后删除选定的固定地址。</summary>
    public IAsyncRelayCommand<NetworkAddressRow> RemoveCommand { get; }

    /// <summary>校验并确认本次修改。</summary>
    public IAsyncRelayCommand ApplyCommand { get; }

    /// <summary>丢弃待提交的修改。</summary>
    public IRelayCommand CancelCommand { get; }

    /// <summary>初始化独立编辑值，不在填写时触发远端操作。</summary>
    /// <param name="address">要编辑的原 CIDR，新增时为空。</param>
    private void Begin(string address)
    {
        if (!Selected.Info.Editable)
            return;
        editing = address;
        var parts = address.Split('/');
        Ip = parts[0];
        Prefix = parts.Length == 2 ? parts[1] : "24";
        SetLocalError(null);
        OnPropertyChanged(nameof(EditLabel));
        OnPropertyChanged(nameof(Editing));
    }

    /// <summary>切换接口或取消时清除待编辑的地址与错误。</summary>
    private void Cancel()
    {
        editing = null;
        SetLocalError(null);
        Ip = Prefix = "";
        OnPropertyChanged(nameof(Editing));
    }

    /// <summary>校验通过后才允许工作台发起远端操作。</summary>
    /// <param name="original">要替换或删除的原 CIDR。</param>
    /// <param name="replacement">新的 CIDR，删除时为空。</param>
    /// <returns>校验和提交任务。</returns>
    private Task SubmitAsync(string original, string replacement)
    {
        var adapter = Selected.Info;
        SetLocalError(() => NetworkAddressRules.Validate(Snapshot, adapter, original, replacement));
        return Error == "" ? submit(this, original, replacement) : Task.CompletedTask;
    }
}
