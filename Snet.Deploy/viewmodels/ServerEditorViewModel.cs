using System.Collections.ObjectModel;
using System.Collections.Immutable;

namespace Snet.Deploy;

/// <summary>在隔离的副本中编辑 SSH 身份，管理部署包的勾选、筛选和部署顺序。</summary>
internal sealed class ServerEditorViewModel : EditorViewModel
{
    readonly Target? original;
    readonly Func<Target, Task> save;
    readonly bool enableConnectionTest;
    Target? verified;

    /// <summary>加载可取消的服务器副本，复制时不沿用凭据和主机信任。</summary>
    /// <param name="original">原始服务器。新建时为 null。</param>
    /// <param name="copy">是否从原始服务器复制一份独立配置。</param>
    /// <param name="packages">现有部署包目录。</param>
    /// <param name="save">校验后保存服务器的异步回调。</param>
    /// <param name="createPackage">从服务器编辑器创建新包的回调。</param>
    /// <param name="enableConnectionTest">真实工作区显式启用 SSH 测试，演示模式禁止访问网络。</param>
    /// <param name="locations">工作区所有服务器的项目与路径，以及尚无设备的分组。</param>
    public ServerEditorViewModel(Target? original, bool copy, IReadOnlyList<PackageProfile> packages,
        Func<Target, Task> save, Func<PackageProfile?> createPackage, bool enableConnectionTest = false,
        IEnumerable<ServerGroupPath>? locations = null)
    {
        this.save = save;
        this.enableConnectionTest = enableConnectionTest;
        this.original = copy ? null : original;
        var server = original ?? new Target();
        Title = copy ? Translate("复制服务器", "Duplicate server") : original == null ? Translate("添加服务器", "Add server") : Translate("编辑服务器", "Edit server");
        Connection = new ConnectionSettings(copy ? server with { Name = server.Name + Translate(" 副本", " copy"), Key = "", Secret = "", SudoPassword = "" } : server, locations);
        Connection.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName is nameof(ConnectionSettings.Name) or nameof(ConnectionSettings.Project) or nameof(ConnectionSettings.SudoPassword)
                or nameof(ConnectionSettings.GroupPath) or nameof(ConnectionSettings.GroupPaths) or nameof(ConnectionSettings.Tags))
                return;
            verified = null;
            ConnectionStatus = "";
        };
        TestCommand = new AsyncRelayCommand(TestConnectionAsync, () => enableConnectionTest && !IsSaving);
        CancelTestCommand = new RelayCommand(TestCommand.Cancel);
        ClearSearchCommand = new RelayCommand(() => Search = "");
        EditOverrideCommand = new RelayCommand<PackageChoice>(EditOverride);
        MoveUpCommand = MoveCommand(-1);
        MoveDownCommand = MoveCommand(1);
        // 回显时遵循该服务器保存的顺序。未绑定的包仍按目录顺序列在末尾。
        var linked = server.PackageIds.Select((id, index) => (id, index)).ToDictionary(pair => pair.id, pair => pair.index);
        foreach (var package in packages.OrderBy(item => linked.GetValueOrDefault(item.Id, int.MaxValue)))
            AddChoice(package, linked.ContainsKey(package.Id) || original == null && packages.Count == 1, server.PackageOverrides.GetValueOrDefault(package.Id));
        AddPackageCommand = new RelayCommand(() =>
        {
            if (createPackage() is not { } profile)
                return;
            Search = "";
            AddChoice(profile, true);
            RefreshSelection();
            Error = "";
        });
    }

    /// <summary>仅启用通过显式测试命令发起的连接，不在加载、编辑和保存时自动连接。</summary>
    public IAsyncRelayCommand TestCommand { get; }

    /// <summary>取消当前连接测试。</summary>
    public IRelayCommand CancelTestCommand { get; }

    /// <summary>由宿主窗口在自己的 Snet 消息层核对首次连接指纹。</summary>
    internal Func<string, string, Task<bool>>? ConfirmFingerprint { get; set; }

    /// <summary>由服务器窗口承载专属配置弹窗，使焦点与取消操作只作用于当前编辑器。</summary>
    internal Action<PackageOverrideEditorViewModel>? OpenOverrideEditor { get; set; }

    /// <summary>编辑已勾选部署包在当前服务器上的专属设置。</summary>
    public IRelayCommand<PackageChoice> EditOverrideCommand { get; }

    /// <summary>仅在应用时更新该行的临时副本。外层服务器取消编辑时一并丢弃。</summary>
    /// <param name="choice">当前服务器已勾选的包。</param>
    void EditOverride(PackageChoice? choice)
    {
        if (!CanEdit || IsSaving || choice?.Selected != true || !Choices.Contains(choice))
            return;
        OpenOverrideEditor?.Invoke(new PackageOverrideEditorViewModel(choice, Connection.Name, value =>
        {
            choice.Override = value;
            if (HasSearch)
                OnPropertyChanged(nameof(FilteredChoices));
        }));
    }

    /// <summary>测试只代表当前输入的 SSH 身份，不代表运行时或服务校验通过。</summary>
    public string ConnectionStatus
    {
        get => GetProperty(() => ConnectionStatus) ?? "";
        private set => SetProperty(() => ConnectionStatus, value);
    }

    /// <summary>测试期间锁定登录字段及保存按钮，仍允许单独取消。</summary>
    public bool IsTesting
    {
        get => GetProperty(() => IsTesting);
        private set
        {
            SetProperty(() => IsTesting, value);
            OnPropertyChanged(nameof(CanEdit));
            SaveCommand.NotifyCanExecuteChanged();
        }
    }

    /// <summary>测试期间保持登录快照不变。</summary>
    public bool CanEdit => !IsTesting;

    /// <summary>编辑器不能并行保存和测试。</summary>
    protected override bool CanSave => base.CanSave && !IsTesting;

    /// <summary>隔离认证方式和主机信任，仅同一 SSH 地址可以使用已保存的指纹。</summary>
    /// <returns>待校验的连接副本。</returns>
    Target CreateConnection()
    {
        var target = Connection.Apply(new Target { Approved = true });
        target.ValidateConnection();
        // 表单保留用户填写的凭据。主机或端口变化后必须先核对新端点，不能沿用原主机信任。
        if (original?.SameHost(target) == true)
            target.Pin = original.Pin;
        if (verified?.SameHost(target) == true && verified.User == target.User && verified.Key == target.Key && verified.Secret == target.Secret)
        {
            target.Pin = verified.Pin;
            target.SshVerified = true;
            target.State = "已连接";
        }
        return target;
    }

    /// <summary>仅握手并认证。首次连接须在当前窗口核对 SHA256，不执行任何命令。</summary>
    /// <param name="token">取消测试或关闭编辑窗口时触发的令牌。</param>
    /// <returns>完成握手、指纹核对和临时连接回收的任务。</returns>
    async Task TestConnectionAsync(CancellationToken token)
    {
        if (!enableConnectionTest || IsSaving || IsTesting || ConfirmFingerprint is not { } confirm)
            return;
        IsTesting = true;
        Error = "";
        ConnectionStatus = Translate("正在连接 SSH…", "Connecting to SSH…");
        try
        {
            // 命令和关窗事件只能同步 Cancel。令牌回调只转发请求，实际断开连接不阻塞窗口。
            await using var operation = new UiCancellation();
            using var registration = token.Register(() => UiCancellation.Request(operation));
            var target = CreateConnection();
            verified = null;
            if (target.Pin.Length == 0)
            {
                await using var probe = new Remote(target);
                var hash = await probe.ProbeAsync(operation.Token);
                token.ThrowIfCancellationRequested();
                if (!await confirm(Translate("核对 SSH 主机指纹", "Verify SSH host key"), target.HostKeyPrompt(hash)))
                    throw new InvalidOperationException(Translate("未信任主机", "Host not trusted"));
                target.Pin = hash;
            }
            token.ThrowIfCancellationRequested();
            await using var remote = new Remote(target);
            await remote.OpenShellAsync(operation.Token);
            token.ThrowIfCancellationRequested();
            verified = target;
            ConnectionStatus = Translate("SSH 认证成功。保存后记住指纹。", "SSH verified. Save to keep the host key.");
        }
        catch (Exception) when (token.IsCancellationRequested)
        {
            ConnectionStatus = Translate("连接测试已取消", "SSH test cancelled");
        }
        catch (Exception error)
        {
            ConnectionStatus = "";
            Error = error.Message;
        }
        finally { IsTesting = false; }
    }

    /// <summary>按完整列表顺序保存所有已勾选包，包括搜索时暂时隐藏的项目。</summary>
    /// <returns>保存服务器关联的异步任务。</returns>
    protected override Task CommitAsync()
    {
        var target = CreateConnection();
        target.PackageIds = Choices.Where(choice => choice.Selected).Select(choice => choice.Package.Id).ToArray();
        target.PackageOverrides = Choices.Where(choice => choice.Selected && choice.HasOverride)
            .ToImmutableDictionary(choice => choice.Package.Id, choice => choice.Override!);
        return save(PackageCatalog.Materialize([target], Choices.Select(choice => choice.Package).ToArray()).Single());
    }

    /// <summary>向编辑副本加入部署包，并观察勾选变化。</summary>
    /// <param name="package">共享包的只读引用。</param>
    /// <param name="selected">初始勾选状态。</param>
    /// <param name="customization">原服务器上该包的不可变专属设置。</param>
    void AddChoice(PackageProfile package, bool selected, PackageOverride? customization = null)
    {
        var choice = new PackageChoice(package, selected) { Override = customization };
        choice.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(PackageChoice.Selected))
                RefreshSelection();
        };
        Choices.Add(choice);
    }

    /// <summary>创建调整顺序的命令。筛选期间保持顺序不变，避免跨越不可见的选项。</summary>
    /// <param name="direction">上移为负一，下移为正一。</param>
    /// <returns>仅存在相邻选中项时可执行的命令。</returns>
    IRelayCommand<PackageChoice> MoveCommand(int direction) => new RelayCommand<PackageChoice>(choice =>
    {
        int index = Neighbor(choice, direction);
        if (index < 0)
            return;
        Choices.Move(Choices.IndexOf(choice!), index);
        RefreshSelection();
    }, choice => Neighbor(choice, direction) >= 0);

    /// <summary>寻找当前部署顺序中上一个或下一个已选包。</summary>
    /// <param name="choice">准备移动的包。</param>
    /// <param name="direction">列表中的移动方向。</param>
    /// <returns>相邻项下标，无法移动时返回负一。</returns>
    int Neighbor(PackageChoice? choice, int direction)
    {
        if (choice?.Selected != true || Search.Trim().Length != 0)
            return -1;
        int index = Choices.IndexOf(choice);
        if (index < 0)
            return -1;
        for (int i = index + direction; i >= 0 && i < Choices.Count; i += direction)
            if (Choices[i].Selected)
                return i;
        return -1;
    }

    /// <summary>同步包总数与排序按钮的可用状态。</summary>
    void RefreshSelection()
    {
        OnPropertyChanged(nameof(SelectionText));
        MoveUpCommand.NotifyCanExecuteChanged();
        MoveDownCommand.NotifyCanExecuteChanged();
    }

    /// <summary>在本机部署列表中前移。</summary>
    public IRelayCommand<PackageChoice> MoveUpCommand { get; }

    /// <summary>在本机部署列表中后移。</summary>
    public IRelayCommand<PackageChoice> MoveDownCommand { get; }

    /// <summary>按名称、服务名、入口或监听地址筛选，保留所有勾选关系。</summary>
    public string Search
    {
        get => GetProperty(() => Search) ?? "";
        set
        {
            if (!SetProperty(() => Search, value ?? ""))
                return;
            OnPropertyChanged(nameof(HasSearch));
            OnPropertyChanged(nameof(FilteredChoices));
            RefreshSelection();
        }
    }

    /// <summary>文本框存在内容时显示清空按钮，隐藏占位说明。</summary>
    public bool HasSearch => Search.Length != 0;

    /// <summary>恢复完整部署包列表，保留勾选项及其顺序。</summary>
    public IRelayCommand ClearSearchCommand { get; }

    /// <summary>搜索结果与全量列表共享相同的编辑副本。</summary>
    public IReadOnlyList<PackageChoice> FilteredChoices
    {
        get
        {
            string query = Search.Trim();
            return query.Length == 0 ? Choices : Choices.Where(choice =>
                choice.Package.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                choice.EffectivePackage.Settings.Service.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                choice.EffectivePackage.Detail.Contains(query, StringComparison.OrdinalIgnoreCase)).ToArray();
        }
    }

    /// <summary>已勾选的包数与总数。</summary>
    public string SelectionText => Translate("已选 ", "Selected ") + Choices.Count(choice => choice.Selected) + " / " + Choices.Count;

    /// <summary>窗口标题。</summary>
    public string Title { get; }

    /// <summary>连接配置副本。</summary>
    public ConnectionSettings Connection { get; }

    /// <summary>可多选的部署包。</summary>
    public ObservableCollection<PackageChoice> Choices { get; } = [];

    /// <summary>在当前服务器编辑会话中创建共享包并自动勾选。</summary>
    public IRelayCommand AddPackageCommand { get; }
}
