using MaterialDesignThemes.Wpf;

namespace Snet.Deploy;

/// <summary>编辑服务器与部署包这一对关联的专属属性。应用前不回写外层表单。</summary>
internal sealed class PackageOverrideEditorViewModel : EditorViewModel
{
    readonly Action<PackageOverride?> apply;
    readonly Target defaults;

    /// <summary>加载共享值和已保存的专属设置。端口仅编辑首个监听地址。</summary>
    /// <param name="choice">服务器表单内的包选择副本。</param>
    /// <param name="serverName">服务器表单中填写的名称。</param>
    /// <param name="apply">校验成功后交给外层表单的回调，空值表示全部继承。</param>
    public PackageOverrideEditorViewModel(PackageChoice choice, string serverName, Action<PackageOverride?> apply)
    {
        this.apply = apply;
        defaults = choice.Package.Settings;
        var saved = choice.Override;
        var listener = Target.ParseListener(defaults.ListenUrl.Split(';', 2)[0]);
        Title = Translate("服务器专属配置", "Server-specific settings") + (string.IsNullOrWhiteSpace(serverName) ? "" : " · " + serverName.Trim());
        PackageName = choice.Package.Name;
        ListenHost = TextField(Translate("启动 IP", "Listen IP"), PackIconKind.IpNetworkOutline, listener?.Host ?? "", saved?.ListenHost);
        ListenPort = TextField(Translate("启动端口", "Listen port"), PackIconKind.Ethernet, listener?.Port.ToString() ?? "", saved?.ListenPort?.ToString());
        Folder = TextField(Translate("Ubuntu 目录", "Ubuntu Folder"), PackIconKind.FolderOutline, defaults.Folder, saved?.Folder);
        Service = TextField(Translate("服务名", "Service"), PackIconKind.CogOutline, defaults.Service, saved?.Service);
        Arguments = TextField(Translate("启动参数", "Arguments"), PackIconKind.Console, defaults.Arguments, saved?.Arguments);
        HealthUrl = TextField(Translate("健康检查", "Health URL"), PackIconKind.HeartPulse,
            PackageOverride.InheritHealthUrl(defaults, saved?.ListenPort), saved?.HealthUrl);
        Variables = TextField(Translate("环境变量", "Environment"), PackIconKind.CodeBraces,
            defaults.EnvironmentLines.ReplaceLineEndings(), saved?.EnvironmentLines?.ReplaceLineEndings());
        Enable = new(Translate("开机自启", "Auto-start"), PackIconKind.Power, defaults.Enable, saved?.Enable != null, saved?.Enable ?? defaults.Enable);
        RestartOnFailure = new(Translate("异常退出自动重启", "Restart on failure"), PackIconKind.RestartAlert, defaults.RestartOnFailure,
            saved?.RestartOnFailure != null, saved?.RestartOnFailure ?? defaults.RestartOnFailure);
        ListenPort.PropertyChanged += (_, change) =>
        {
            if (change.PropertyName == nameof(ListenPort.Value))
                HealthUrl.UpdateDefault(PackageOverride.InheritHealthUrl(defaults, ListenPort.IsCustom && int.TryParse(ListenPort.Value, out int port) ? port : null));
        };
        ResetCommand = new RelayCommand(Reset);
    }

    /// <summary>当前服务器专属配置的窗口标题。</summary>
    public string Title { get; }

    /// <summary>当前勾选的部署包名称。</summary>
    public string PackageName { get; }

    /// <summary>首个监听地址的 IP 或主机名。</summary>
    public PackageOverrideField<string> ListenHost { get; }

    /// <summary>首个监听地址的端口。</summary>
    public PackageOverrideField<string> ListenPort { get; }

    /// <summary>服务发布目录。</summary>
    public PackageOverrideField<string> Folder { get; }

    /// <summary>systemd 服务名。</summary>
    public PackageOverrideField<string> Service { get; }

    /// <summary>启动参数。</summary>
    public PackageOverrideField<string> Arguments { get; }

    /// <summary>回环健康检查地址。</summary>
    public PackageOverrideField<string> HealthUrl { get; }

    /// <summary>开机自启选项。</summary>
    public PackageOverrideField<bool> Enable { get; }

    /// <summary>异常退出自动重启选项。</summary>
    public PackageOverrideField<bool> RestartOnFailure { get; }

    /// <summary>多行的非敏感环境变量，独立于监听地址。</summary>
    public PackageOverrideField<string> Variables { get; }

    /// <summary>将当前弹窗内的草稿恢复到共享包的默认设置。</summary>
    public IRelayCommand ResetCommand { get; }

    /// <summary>创建可区分空值和未勾选状态的输入项。</summary>
    /// <param name="label">属性名称。</param>
    /// <param name="icon">属性图标。</param>
    /// <param name="inherited">共享包的当前值。</param>
    /// <param name="custom">已保存的专属值，空引用表示继承。</param>
    /// <returns>携带独立草稿的属性行。</returns>
    static PackageOverrideField<string> TextField(string label, PackIconKind icon, string inherited, string? custom) =>
        new(label, icon, inherited, custom != null, custom ?? inherited);

    /// <summary>在当前编辑副本恢复继承，仍需点击应用才会修改服务器表单。</summary>
    void Reset()
    {
        ListenHost.Reset();
        ListenPort.Reset();
        Folder.Reset();
        Service.Reset();
        Arguments.Reset();
        HealthUrl.Reset();
        Enable.Reset();
        RestartOnFailure.Reset();
        Variables.Reset();
        Error = "";
    }

    /// <summary>只输出已勾选的字段，校验最终生效的设置，不要求本地发布来源已就绪。</summary>
    /// <returns>将有效草稿交还服务器编辑器后完成的任务。</returns>
    protected override Task CommitAsync()
    {
        int? port = null;
        if (ListenPort.IsCustom)
        {
            if (!int.TryParse(ListenPort.Value, out int number) || number is < 1 or > 65535)
                throw new InvalidDataException(Translate("启动端口必须为 1 至 65535 的整数。", "Enter a listen port from 1 to 65535."));
            port = number;
        }
        var customization = new PackageOverride
        {
            ListenHost = ListenHost.IsCustom ? ListenHost.Value.Trim() : null,
            ListenPort = port,
            Folder = Folder.IsCustom ? Folder.Value.Trim() : null,
            Service = Service.IsCustom ? Service.Value.Trim() : null,
            Arguments = Arguments.IsCustom ? Arguments.Value.Trim() : null,
            HealthUrl = HealthUrl.IsCustom ? HealthUrl.Value.Trim() : null,
            EnvironmentLines = Variables.IsCustom ? string.Join("\n", Variables.Value.ReplaceLineEndings("\n")
                .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)) : null,
            Enable = Enable.IsCustom ? Enable.Value : null,
            RestartOnFailure = RestartOnFailure.IsCustom ? RestartOnFailure.Value : null
        };
        var effective = customization.Apply(defaults) with { Name = PackageName, Project = "Package", Host = "localhost" };
        effective.Validate();
        apply(customization.IsEmpty ? null : customization);
        return Task.CompletedTask;
    }
}
