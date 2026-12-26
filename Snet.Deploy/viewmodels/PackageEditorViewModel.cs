using Snet.Windows.Core.handler;

namespace Snet.Deploy;

/// <summary>隔离编辑与原始配置，统一创建、修改和复制的保存逻辑。</summary>
internal sealed class PackageEditorViewModel : BindNotify
{
    /// <summary>合并两组输入，避免直接修改列表绑定的目标。</summary>
    Target Draft => Publish.Apply(Connection.Apply(new Target { Approved = true, UnitDescription = description, RestartSeconds = delay }));

    int sourceRevision;
    bool detecting;

    /// <summary>只有识别失败或主动选择手动设置时才展示入口和版本。</summary>
    public bool ManualSource
    {
        get => GetProperty(() => ManualSource);
        set
        {
            SetProperty(() => ManualSource, value);
            OnPropertyChanged(nameof(AutoSource));
        }
    }

    /// <summary>自动识别模式下保留文本可读、可复制。</summary>
    public bool AutoSource => !ManualSource;

    /// <summary>避免新建时显示缺少服务名和入口的无效单元内容。</summary>
    public bool ShowUnit => EditingUnit || (Connection.Service.Trim() != "" && Connection.Folder.Trim() != "" && Publish.Entry.Trim() != "");

    /// <summary>防抖读取元数据，丢弃过期识别结果。</summary>
    async Task DetectSourceAsync(string file, int revision)
    {
        detecting = true;
        try
        {
            await Task.Delay(250);
            if (revision != sourceRevision)
                return;
            var result = await Task.Run(() => SourceInfo.Detect(file));
            if (revision != sourceRevision)
                return;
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
            ManualSource = false;
            Error = "";
        }
        catch (Exception ex) when (revision == sourceRevision)
        {
            Section = 0;
            ManualSource = true;
            Publish.Entry = "";
            Error = ex.Message + Translate("，请检查来源或手动设置入口和版本。", ". Check source or set entry and version manually.");
        }
        catch (Exception) when (revision != sourceRevision) { }
        finally { if (revision == sourceRevision) detecting = false; }
    }

    string description;
    int delay;

    /// <summary>编辑页导航，新增与编辑均从发布配置开始。</summary>
    public int Section
    {
        get => GetProperty(() => Section);
        private set => SetProperty(() => Section, value);
    }

    /// <summary>切换编辑分区。</summary>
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
        var unit = ServiceUnit.Parse(UnitText, Draft);
        description = unit.UnitDescription;
        delay = unit.RestartSeconds;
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
    public PackageEditorViewModel(PackageProfile? original, Action<PackageProfile> save)
    {
        Section = 0;
        SectionCommand = new RelayCommand<string>(index => Section = int.Parse(index!));
        Title = original == null ? Translate("添加部署包", "Add package") : Translate("编辑部署包", "Edit package");
        var draft = (original?.Settings ?? new Target { Service = "", Folder = "" }) with { Name = original?.Name ?? "" };
        description = draft.UnitDescription;
        delay = draft.RestartSeconds;
        UnitCommand = new RelayCommand(() =>
        {
            try
            {
                if (detecting)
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
                if (!string.IsNullOrWhiteSpace(text) && !detecting)
                {
                    EditingUnit = true;
                    UnitText = text;
                }
            }
            catch (Exception ex) { Error = ex.Message; }
        });
        DiscardUnitCommand = new RelayCommand(() => { EditingUnit = false; RefreshUnit(); Error = ""; });
        Publish = new PublishSettings(draft);
        Connection = new PackageSettings(draft, Publish);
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
                if (current.ListenUrl == "")
                    lines.Add("ASPNETCORE_URLS=http://127.0.0.1:7000");
                Publish.EnvironmentText = string.Join(Environment.NewLine, lines);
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
                _ = DetectSourceAsync(Publish.Source.Trim(), ++sourceRevision);
            if (e.PropertyName == nameof(Publish.EnvironmentText))
                ReadAddress();
            RefreshUnit();
        };
        SaveCommand = new RelayCommand(() =>
        {
            try
            {
                if (detecting)
                    throw new InvalidDataException(Translate("正在识别发布来源，请稍候", "Reading source, please wait"));
                if (EditingUnit)
                    ApplyUnit();
                var values = Draft;
                var target = values with
                {
                    Folder = values.Folder.Trim().TrimEnd('/'),
                    Source = values.Source.Trim(),
                    Host = values.Host.Trim(),
                    Name = values.Name.Trim(),
                    Project = values.Project.Trim(),
                    Key = values.Key.Trim(),
                    Arguments = values.Arguments.Trim(),
                    ListenUrl = values.ListenUrl.Trim(),
                    Entry = values.Entry.Trim()
                };
                target.Validate();
                if (!Path.IsPathFullyQualified(target.Source))
                    throw new InvalidDataException(Translate("需要绝对路径", "Use an absolute path"));
                save(PackageProfile.From(target, target.Name, original?.Id));
                Saved?.Invoke();
            }
            catch (Exception exception) { Error = exception.Message; }
        });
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
            else if (url.Length == 0)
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
        syncing = true;
        try
        {
            var lines = Publish.EnvironmentText.ReplaceLineEndings("\n").Split('\n').ToList();
            int index = lines.FindIndex(x => x.TrimStart().StartsWith("ASPNETCORE_URLS=") ||
                x.TrimStart().StartsWith("Environment=\"ASPNETCORE_URLS=") || x.TrimStart().StartsWith("Environment=ASPNETCORE_URLS="));
            string old = index < 0 ? "" : lines[index].Trim().TrimEnd('"');
            string scheme = old.Contains("https://") ? "https" : "http";
            string extra = old.IndexOf(';') is int pos && pos >= 0 ? old[pos..] : "";
            string address = $"ASPNETCORE_URLS={scheme}://{Connection.StartIp.Trim()}:{Connection.StartPort.Trim()}{extra}";
            if (Connection.StartIp == "" && Connection.StartPort == "")
            {
                if (index >= 0)
                    lines.RemoveAt(index);
            }
            else if (index >= 0)
                lines[index] = address;
            else
                lines.Add(address);
            Publish.EnvironmentText = string.Join(Environment.NewLine, lines);
        }
        finally { syncing = false; }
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

    /// <summary>保存失败原因。</summary>
    public string Error
    {
        get => GetProperty(() => Error) ?? "";
        private set => SetProperty(() => Error, value);
    }

    /// <summary>执行验证和持久化。</summary>
    public IRelayCommand SaveCommand
    {
        get;
    }

    /// <summary>仅保存成功后通知视图关闭。</summary>
    public event Action? Saved;
}
