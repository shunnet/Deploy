using Snet.Windows.Core.handler;

namespace Snet.Deploy;

/// <summary>隔离编辑与原始配置，统一创建、修改和复制的保存逻辑。</summary>
internal sealed class PackageEditorViewModel : EditorViewModel
{
    readonly Func<PackageProfile, Task> save;
    readonly Guid? packageId;

    /// <summary>合并两组输入，避免直接修改列表绑定的目标。</summary>
    Target Draft => Publish.Apply(Connection.Apply(new Target { Approved = true, UnitDescription = description, RestartSeconds = delay }));

    int sourceRevision;
    bool retryDetection;

    /// <summary>当前来源的最新识别请求是否仍待返回。</summary>
    public bool IsDetecting
    {
        get => GetProperty(() => IsDetecting);
        private set => SetProperty(() => IsDetecting, value);
    }

    /// <summary>识别失败或主动选择手动设置时开放入口和版本编辑。</summary>
    public bool ManualSource
    {
        get => GetProperty(() => ManualSource);
        set
        {
            if (!SetProperty(() => ManualSource, value))
                return;
            retryDetection = false;
            OnPropertyChanged(nameof(AutoSource));
            if (value)
                CancelDetection();
            else if (Publish.Source.Trim() != "")
                _ = DetectSourceAsync(Publish.Source.Trim(), ++sourceRevision);
        }
    }

    /// <summary>自动识别模式下保留文本可读、可复制。</summary>
    public bool AutoSource => !ManualSource;

    /// <summary>避免新建时显示缺少服务名和入口的无效单元内容。</summary>
    public bool ShowUnit => EditingUnit || (Connection.Service.Trim() != "" && Connection.Folder.Trim() != "" && Publish.Entry.Trim() != "");

    /// <summary>切换到手动模式或关窗时废弃所有尚未完成的识别结果。</summary>
    internal void CancelDetection()
    {
        sourceRevision++;
        IsDetecting = false;
    }

    /// <summary>防抖读取元数据。仅自动模式下最新的请求可以回填表单。</summary>
    /// <param name="file">本机项目或 ZIP 的绝对路径。</param>
    /// <param name="revision">此次请求对应的编辑序号。</param>
    /// <returns>包含后台读取和界面回填的异步任务。</returns>
    async Task DetectSourceAsync(string file, int revision)
    {
        IsDetecting = true;
        try
        {
            await Task.Delay(250);
            if (revision != sourceRevision || ManualSource)
                return;
            var result = await Task.Run(() => SourceInfo.Detect(file));
            if (revision != sourceRevision || ManualSource)
                return;
            if (result.Net is < 6 or > 30)
                throw new InvalidDataException(Translate("仅支持 .NET 6 至 30", "Select .NET 6 through 30"));
            IsDetecting = false;
            Publish.Entry = result.Entry;
            Publish.Net = result.Net;
            Publish.ReleaseVersion = "";
            if (Connection.Name == "")
                Connection.Name = Path.GetFileNameWithoutExtension(result.Entry);
            string slug = System.Text.RegularExpressions.Regex.Replace(Path.GetFileNameWithoutExtension(result.Entry).ToLowerInvariant(), "[^a-z0-9]+", "-").Trim('-');
            if (slug.Length > 0)
            {
                if (Connection.Service == "")
                    Connection.Service = slug;
                if (Connection.Folder == "")
                    Connection.Folder = "/opt/snet/" + slug;
            }
            Error = "";
        }
        catch (Exception ex)
        {
            if (revision != sourceRevision)
                return;
            Section = 0;
            ManualSource = true;
            Publish.Entry = "";
            // 用户可能只是暂时清空了来源。尚未手动填值时，更换文件应继续自动识别。
            retryDetection = true;
            Error = ex.Message + Translate("，请检查来源或手动设置入口和版本。", ". Check source or set entry and version manually.");
        }
        finally { if (revision == sourceRevision) IsDetecting = false; }
    }

    string description;
    int delay;

    /// <summary>编辑页导航，新增与编辑均从发布配置开始。</summary>
    public int Section
    {
        get => GetProperty(() => Section);
        private set => SetProperty(() => Section, value);
    }

    /// <summary>切换发布配置或服务与环境。健康检查随发布配置一同显示。</summary>
    public IRelayCommand<string> SectionCommand { get; }

    /// <summary>启动项变更时更新右侧单元预览，保留用户正在编辑的原文。</summary>
    void RefreshUnit()
    {
        OnPropertyChanged(nameof(ShowUnit));
        OnPropertyChanged(nameof(CommandPreview));
        if (EditingUnit)
            return;
        try { UnitText = ServiceUnit.Format(Draft); }
        catch (InvalidDataException exception) { UnitText = "# " + exception.Message; }
    }

    /// <summary>当前是否展示整段服务配置。</summary>
    public bool EditingUnit
    {
        get => GetProperty(() => EditingUnit);
        private set
        {
            SetProperty(() => EditingUnit, value);
            OnPropertyChanged(nameof(ShowUnit));
        }
    }

    /// <summary>完整的单元文件草稿，解析失败时保留原文。</summary>
    public string UnitText
    {
        get => GetProperty(() => UnitText) ?? "";
        set => SetProperty(() => UnitText, value);
    }

    /// <summary>在属性面板和整段编辑间切换。</summary>
    public IRelayCommand UnitCommand { get; }

    /// <summary>复制完整服务文本。</summary>
    public IAsyncRelayCommand CopyUnitCommand { get; }

    /// <summary>替换全部服务文本。</summary>
    public IRelayCommand PasteUnitCommand { get; }

    /// <summary>放弃尚未应用的文本变更。</summary>
    public IRelayCommand DiscardUnitCommand { get; }

    /// <summary>仅在整段解析成功后同步到各个启动字段。</summary>
    void ApplyUnit()
    {
        // 整段粘贴可以修复无效环境变量，解析前不能要求旧的环境文本本身有效。
        var unit = ServiceUnit.Parse(UnitText, Connection.Apply(new Target()));
        description = unit.UnitDescription;
        delay = unit.RestartSeconds;
        Publish.UserService = unit.UserService;
        if (Publish.Entry != unit.Entry)
            ManualSource = true;
        Publish.Entry = unit.Entry;
        Publish.Arguments = unit.Arguments;
        Publish.EnvironmentText = ServiceUnit.EnvironmentText(unit);
        Publish.RestartOnFailure = unit.RestartOnFailure;
        Publish.AlwaysRestart = unit.AlwaysRestart;
        EditingUnit = false;
        RefreshUnit();
        Error = "";
    }

    /// <summary>将未配置的代理例外和本地监听地址补入可编辑文本。</summary>
    public IRelayCommand AddEnvironmentCommand { get; }

    /// <summary>独立编辑可复用包，不操作服务器身份。</summary>
    /// <param name="original">原始部署包。新建时为 null。</param>
    /// <param name="save">保存已通过校验的部署包。</param>
    public PackageEditorViewModel(PackageProfile? original, Func<PackageProfile, Task> save)
    {
        this.save = save;
        packageId = original?.Id;
        Section = 0;
        SectionCommand = new RelayCommand<string>(index => Section = index == "1" ? 1 : 0);
        Title = original == null ? Translate("添加部署包", "Add package") : Translate("编辑部署包", "Edit package");
        var draft = (original?.Settings ?? new Target { Service = "", Folder = "" }) with { Name = original?.Name ?? "" };
        description = draft.UnitDescription;
        delay = draft.RestartSeconds;
        UnitCommand = new RelayCommand(() =>
        {
            try
            {
                if (IsDetecting)
                    throw new InvalidDataException(Translate("正在识别发布来源，请稍候", "Reading source, please wait"));
                if (EditingUnit)
                    ApplyUnit();
                else
                {
                    UnitText = ServiceUnit.Format(Draft);
                    EditingUnit = true;
                    Error = "";
                }
            }
            catch (InvalidDataException ex) { Error = ex.Message; }
        });
        CopyUnitCommand = new AsyncRelayCommand(async () =>
        {
            try { await InjectionWpf.GetService<IDesktopDialogs>().CopyAsync(UnitText); }
            catch (Exception ex) { Error = ex.Message; }
        });
        PasteUnitCommand = new RelayCommand(() =>
        {
            try
            {
                var text = InjectionWpf.GetService<IDesktopDialogs>().PasteText();
                if (!string.IsNullOrWhiteSpace(text))
                {
                    if (IsDetecting)
                        throw new InvalidDataException(Translate("正在识别发布来源，请稍候", "Reading source, please wait"));
                    EditingUnit = true;
                    UnitText = text;
                }
            }
            catch (Exception ex) { Error = ex.Message; }
        });
        DiscardUnitCommand = new RelayCommand(() => { EditingUnit = false; RefreshUnit(); Error = ""; });
        Publish = new PublishSettings(draft);
        Connection = new PackageSettings(draft, Publish);
        ManualSource = draft.ReleaseVersion.Length > 0;
        AddEnvironmentCommand = new RelayCommand(() =>
        {
            try
            {
                var current = ServiceUnit.ApplyEnvironment(new Target(), Publish.EnvironmentText);
                var lines = new List<string>();
                if (!string.IsNullOrWhiteSpace(Publish.EnvironmentText))
                    lines.Add(Publish.EnvironmentText.TrimEnd('\r', '\n'));
                if (!current.EnvironmentLines.Split('\n').Any(line => line.StartsWith("NO_PROXY=", StringComparison.Ordinal)))
                    lines.Add("NO_PROXY=localhost,127.0.0.1");
                string text = string.Join(Environment.NewLine, lines);
                Publish.EnvironmentText = current.ListenUrl == "" ? ServiceUnit.UpdateEndpoint(text, "127.0.0.1", "7000") : text;
                Error = "";
            }
            catch (InvalidDataException ex) { Error = ex.Message; }
        });
        if (original == null)
            AddEnvironmentCommand.Execute(null);
        RefreshUnit();
        Connection.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(PackageSettings.StartIp) or nameof(PackageSettings.StartPort))
                WriteAddress();
            RefreshUnit();
        };
        ReadAddress();
        Publish.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(Publish.Source))
            {
                if (retryDetection)
                    ManualSource = false;
                else if (!ManualSource)
                    _ = DetectSourceAsync(Publish.Source.Trim(), ++sourceRevision);
            }
            if (e.PropertyName is nameof(Publish.Entry) or nameof(Publish.NetText) or nameof(Publish.ReleaseVersion))
            {
                retryDetection = false;
                if (IsDetecting)
                    ManualSource = true;
            }
            if (e.PropertyName == nameof(Publish.EnvironmentText))
                ReadAddress();
            RefreshUnit();
        };
    }

    /// <summary>应用整段修改，校验来源和启动参数后保存独立快照。</summary>
    /// <returns>部署包持久化任务。</returns>
    protected override Task CommitAsync()
    {
        if (IsDetecting)
            throw new InvalidDataException(Translate("正在识别发布来源，请稍候", "Reading source, please wait"));
        if (EditingUnit)
            ApplyUnit();
        if (Publish.Net is < 6 or > 30)
        {
            Section = 0;
            ManualSource = true;
            throw new InvalidDataException(Translate("请选择 .NET 主版本（6 至 30）", "Select a .NET major version (6–30)"));
        }
        var values = Draft;
        var target = values with
        {
            Folder = values.Folder.Trim().TrimEnd('/'),
            Source = values.Source.Trim(),
            Name = values.Name.Trim(),
            Service = values.Service.Trim(),
            Arguments = values.Arguments.Trim(),
            HealthUrl = values.HealthUrl.Trim(),
            ListenUrl = values.ListenUrl.Trim(),
            Entry = values.Entry.Trim()
        };
        target.Validate();
        if (!SourceInfo.IsLocalPath(target.Source))
            throw new InvalidDataException(Translate("需要本机绝对路径", "Use an absolute local path"));
        if (!target.IsZip && !target.Source.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException(Translate("请选择 .csproj 或 .zip", "Choose a .csproj or .zip"));
        return save(PackageProfile.From(target, target.Name, packageId));
    }

    bool syncing;

    /// <summary>从环境变量回填第一个监听端点，保留多地址及 HTTPS。</summary>
    void ReadAddress()
    {
        if (syncing)
            return;
        syncing = true;
        try
        {
            var url = Draft.ListenUrl.Split(';')[0];
            if (Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https")
            {
                Connection.StartIp = uri.Host;
                Connection.StartPort = uri.Port.ToString();
            }
            else
                Connection.StartIp = Connection.StartPort = "";
        }
        catch (InvalidDataException) { }
        finally { syncing = false; }
    }

    /// <summary>修改主地址时仅替换对应的环境变量，不丢弃其他行。</summary>
    void WriteAddress()
    {
        if (syncing)
            return;
        string host = Connection.StartIp.Trim();
        string port = Connection.StartPort.Trim();
        syncing = true;
        try
        {
            Publish.EnvironmentText = ServiceUnit.UpdateEndpoint(Publish.EnvironmentText, host, port);
        }
        finally { syncing = false; }
        if (host.Length == 0 && port.Length == 0)
            ReadAddress();
    }

    /// <summary>窗口标题。</summary>
    public string Title
    {
        get;
    }

    /// <summary>连接属性面板。</summary>
    public PackageSettings Connection
    {
        get;
    }

    /// <summary>发布属性面板。</summary>
    public PublishSettings Publish
    {
        get;
    }

    /// <summary>实际将生成的启动命令预览。</summary>
    public string CommandPreview
    {
        get
        {
            try
            {
                var values = Draft;
                return "ExecStart=" + values.StartCommand + (values.ListenUrl == "" ? "" : "\nASPNETCORE_URLS=" + values.ListenUrl);
            }
            catch (InvalidDataException ex) { return ex.Message; }
        }
    }

}
