using System.Collections.ObjectModel;

namespace Snet.Deploy;

/// <summary>服务器仅编辑 SSH 连接和多个部署包关联。</summary>
internal sealed class ServerEditorViewModel : BindNotify
{
    /// <summary>加载可取消的服务器副本，复制时不沿用凭据和主机信任。</summary>
    public ServerEditorViewModel(Target? original, bool copy, IReadOnlyList<PackageProfile> packages, Action<Target> save, Func<PackageProfile?> createPackage)
    {
        var server = original ?? new Target();
        Title = copy ? Translate("复制服务器", "Duplicate server") : original == null ? Translate("添加服务器", "Add server") : Translate("编辑服务器", "Edit server");
        Connection = new ConnectionSettings(copy ? server with { Name = server.Name + Translate(" 副本", " copy"), Key = "", Secret = "", SudoPassword = "" } : server);
        Choices = new(packages.Select(p => new PackageChoice(p, server.PackageIds.Contains(p.Id) || original == null && packages.Count == 1)));
        foreach (var choice in Choices)
            ObserveChoice(choice);
        AddPackageCommand = new RelayCommand(() =>
        {
            if (createPackage() is not { } profile)
                return;
            var choice = new PackageChoice(profile, true);
            ObserveChoice(choice);
            Choices.Add(choice);
            OnPropertyChanged(nameof(SelectionText));
            Error = "";
        });
        SaveCommand = new RelayCommand(() =>
        {
            try
            {
                var ids = Choices.Where(x => x.Selected).Select(x => x.Package.Id).ToArray();
                var values = Connection.Apply(new Target { PackageIds = ids, Approved = true });
                var target = values with
                {
                    Name = values.Name.Trim(), Host = values.Host.Trim(), Project = values.Project.Trim(), Key = values.Key.Trim()
                };
                if ((!server.SameHost(target) || server.User != target.User || server.Key != target.Key) &&
                    (server.Secret != "" && server.Secret == target.Secret || server.SudoPassword != "" && server.SudoPassword == target.SudoPassword))
                    throw new InvalidDataException(Translate("更换主机、账号或密钥请先清除原凭据", "Clear credentials before changing host, account or key"));
                if (server.SameHost(target) && !copy)
                    target.Pin = server.Pin;
                save(PackageCatalog.Materialize([target], Choices.Select(choice => choice.Package).ToArray()).Single());
                Saved?.Invoke();
            }
            catch (Exception ex) { Error = ex.Message; }
        });
    }

    /// <summary>在编辑副本内更新关联数量，不改动服务器原记录。</summary>
    void ObserveChoice(PackageChoice choice)
    {
        choice.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(PackageChoice.Selected))
                OnPropertyChanged(nameof(SelectionText));
        };
    }

    /// <summary>已勾选的包数与总数。</summary>
    public string SelectionText => Translate("已选 ", "Selected ") + Choices.Count(choice => choice.Selected) + " / " + Choices.Count;

    /// <summary>窗口标题。</summary>
    public string Title { get; }

    /// <summary>连接配置副本。</summary>
    public ConnectionSettings Connection { get; }

    /// <summary>可多选的部署包。</summary>
    public ObservableCollection<PackageChoice> Choices { get; }

    /// <summary>在当前服务器编辑会话中创建共享包并自动勾选。</summary>
    public IRelayCommand AddPackageCommand { get; }

    /// <summary>校验失败时保留编辑。</summary>
    public string Error
    {
        get => GetProperty(() => Error) ?? "";
        private set => SetProperty(() => Error, value);
    }

    /// <summary>保存服务器及关联关系。</summary>
    public IRelayCommand SaveCommand { get; }

    /// <summary>保存成功后关闭窗口。</summary>
    public event Action? Saved;
}
