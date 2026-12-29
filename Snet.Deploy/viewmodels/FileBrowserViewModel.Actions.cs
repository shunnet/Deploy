namespace Snet.Deploy;

/// <summary>目录中的右键操作和快捷键共用同一条选择与确认路径。</summary>
internal sealed partial class FileBrowserViewModel
{
    RemoteEntry? menuEntry;

    /// <summary>右键或省略号指向的条目，独立于上传位置。</summary>
    public RemoteEntry? MenuEntry
    {
        get => menuEntry;
        set
        {
            // 刷新后名称和属性可完全相同，安装确认必须指向本次列表的对象。
            menuEntry = value;
            OnPropertyChanged(nameof(MenuEntry));
            OnPropertyChanged(nameof(CanEnter));
            OnPropertyChanged(nameof(HasMenuEntry));
            OnPropertyChanged(nameof(MenuBackground));
            OnPropertyChanged(nameof(CanDownload));
            OnPropertyChanged(nameof(CanChangeSelected));
        }
    }

    /// <summary>菜单是否由具体的文件或文件夹打开。</summary>
    public bool HasMenuEntry => MenuEntry != null;

    /// <summary>列表空白处允许直接在当前目录新建文件夹。</summary>
    public bool MenuBackground => MenuEntry == null;

    /// <summary>判断当前条目能否进入。</summary>
    public bool CanEnter => MenuEntry is { IsDirectory: true, IsLink: false };

    /// <summary>只下载单个普通文件。</summary>
    public bool CanDownload => Ready && Editable && MenuEntry is { IsDirectory: false, IsLink: false };

    /// <summary>执行目录菜单命令。异步对话框返回后重新核对选择。</summary>
    /// <param name="action">操作标识。</param>
    /// <param name="entry">菜单对应项目或键盘操作的选中项目。</param>
    /// <returns>命令及其刷新任务。</returns>
    async Task ActAsync(string? action, RemoteEntry? entry)
    {
        if (action == "dismiss")
        {
            Message = "";
            return;
        }
        var snapshot = listing;
        if (!visible || !target.SshVerified || snapshot == null || read != null)
            return;
        Message = "";
        if (entry != null && !Entries.Contains(entry))
            return;
        bool folder = entry is { IsDirectory: true, IsLink: false };
        try
        {
            switch (action)
            {
                case "copy": await desktop.CopyAsync(entry?.Path ?? CurrentPath); return;
                case "star" when folder: ToggleStar(entry!.Path); return;
                case "properties" when entry != null: dialogs.Properties(entry); return;
                case "open" when folder: await BrowseAsync(entry!.Path); return;
                case "destination" when folder: Selected = entry; return;
            }
            if (!Ready || !MatchesServer)
                return;
            if (action is "install" or "install-admin")
            {
                if (entry is { IsInstaller: true } && CanChangeSelected && ReferenceEquals(entry, MenuEntry) &&
                    (action == "install" || entry.IsAdminInstaller) && Entries.Any(item => ReferenceEquals(item, entry)))
                    prepareInstall?.Invoke(this, RemoteInstaller.Prepare(CurrentPath, entry, action == "install-admin"));
                return;
            }
            if (preview)
            {
                Message = Translate("离线演示，仅可浏览目录。", "Offline preview. Browsing only.");
                return;
            }
            if (action == "download" && CanDownload)
            {
                var destination = dialogs.PickDestination();
                if (Ready && ReferenceEquals(snapshot, listing) && destination != null && Entries.Contains(entry!))
                {
                    var row = new TransferRowViewModel(entry!.Path, false, entry.Size, destination);
                    await RunQueueAsync([row], destination);
                }
                return;
            }
            bool child = action == "child" && folder;
            if (child)
                action = "new";
            bool extract = action == "extract";
            if (action is not ("new" or "rename" or "delete" or "extract") ||
                action != "new" && (entry == null || entry.IsLink || !RemotePath.CanModify(entry.Path)) ||
                extract && entry?.IsArchive != true)
                return;
            var parent = CurrentPath;
            string? destinationPath = null;
            if (action == "delete")
            {
                if (!await desktop.ConfirmAsync(Translate("删除远程项目", "Delete remote item"),
                    $"{target.User}@{target.Host}:{target.Port}\n{entry!.Path}\n\n" +
                    Translate("删除后无法撤销，确定继续？", "This cannot be undone. Continue?")))
                    return;
            }
            else
            {
                var container = child ? entry!.Path : parent;
                var name = dialogs.PromptName(container, action == "new" ? null : entry!.Name, extract);
                if (name == null)
                    return;
                destinationPath = RemotePath.Child(container, name);
            }
            // 断线重连后，同名路径和文件也必须基于新目录快照重新确认。
            if (!Ready || !ReferenceEquals(snapshot, listing) || entry != null && !Entries.Contains(entry) || !MatchesServer)
                return;
            changing = true;
            UpdateActions();
            try
            {
                await operate(target, extract ? "解压中" : "管理文件", async token =>
                {
                    await using var remote = new RemoteFiles(target);
                    try
                    {
                        await remote.OpenAsync(token);
                        if (extract)
                        {
                            await remote.ExtractAsync(entry!.Path, destinationPath!, token);
                            return Translate("已解压到 ", "Extracted to ") + destinationPath;
                        }
                        if (action == "new")
                        {
                            var created = await remote.CreateAsync(destinationPath!, token, async () =>
                            {
                                if (!visible || CurrentPath != parent || !MatchesServer || token.IsCancellationRequested)
                                    return false;
                                var question = $"{target.User}@{target.Host}:{target.Port}\n{destinationPath}\n\n" +
                                    Translate("当前账户没有写入权限。是否仅此次使用 sudo 新建上面的文件夹，并将新目录交给当前账户？父目录和已有文件的权限保持不变。",
                                        "Write access denied. Use sudo once to create this folder for the current account? Parent and existing permissions stay unchanged.");
                                return await desktop.ConfirmAsync(Translate("使用 sudo 新建文件夹", "Create folder with sudo"), question)
                                    && !token.IsCancellationRequested && visible && ReferenceEquals(snapshot, listing) && MatchesServer;
                            });
                            if (!created)
                                return Translate("已取消创建文件夹", "Folder creation cancelled");
                            return Translate("已创建目录 ", "Created folder ") + destinationPath;
                        }
                        if (action == "rename")
                        {
                            await remote.RenameAsync(entry!.Path, destinationPath!, token);
                            return Translate("已重命名为 ", "Renamed to ") + destinationPath;
                        }
                        var recursive = entry!.IsDirectory && await remote.HasEntriesAsync(entry.Path, token);
                        if (recursive && (!visible || !await desktop.ConfirmAsync(
                            Translate("确认删除非空文件夹", "Delete non-empty folder?"),
                            $"{target.User}@{target.Host}:{target.Port}\n{entry.Path}\n\n" +
                            Translate("这会永久删除该文件夹及其全部内容。", "This permanently deletes the folder and everything inside."))))
                            return Translate("已取消删除", "Deletion cancelled");
                        token.ThrowIfCancellationRequested();
                        await remote.DeleteAsync(entry.Path, recursive, token);
                        return Translate("已删除 ", "Deleted ") + entry.Path;
                    }
                    catch (Exception ex)
                    {
                        Message = ex.Message;
                        if (!remote.IsConnected && !token.IsCancellationRequested)
                            disconnected(target);
                        throw;
                    }
                }, CancellationToken.None);
            }
            finally
            {
                changing = false;
                UpdateActions();
            }
            if (visible && parent == CurrentPath)
            {
                var message = Message;
                await ReadAsync(parent);
                if (Message == "")
                    Message = message;
            }
        }
        catch (Exception ex) { Report(ex.Message); }
    }

    /// <summary>演示目录也需要实际出现在父目录中才能联动。</summary>
    /// <param name="path">准备定位的绝对路径。</param>
    /// <returns>模拟目录存在时返回真。</returns>
    static bool DemoExists(string path) => path == "/" ||
        DemoListing(RemotePath.Parent(path)).Entries.Any(entry => entry.Path == path && entry.IsDirectory);

    /// <summary>隔离预览按路径提供固定目录与文件，不接触本机或远程文件系统。</summary>
    /// <param name="path">演示中的绝对路径。</param>
    /// <returns>可供导航与筛选测试的只读数据。</returns>
    static RemoteListing DemoListing(string path)
    {
        string[] names = path switch
        {
            "/" => ["home", "opt", "var", "data", "archive"],
            "/data" => ["captures", "models", "packages", "config.json", "README.txt", "camera-tools.zip", "install.sh"],
            "/archive" => ["logs", "backups", "2026-12.tar.gz"],
            "/home" => ["deploy"],
            "/home/deploy" => ["assets", "downloads", ".config", "notes.txt"],
            "/opt" => ["snet"],
            "/opt/snet" => ["gateway", "monitor"],
            "/opt/snet/gateway" => ["config", "Gateway.dll"],
            "/opt/snet/monitor/config" => ["model.json"],
            "/opt/snet/monitor" => ["config", "models", "logs", "backups", "Monitor.dll", "appsettings.json", "backup.tar.gz", "Viewer_Linux_x86.run", ".cache"],
            "/opt/snet/monitor/models" => ["labels.txt", "detector.onnx"],
            "/var" => ["log"],
            _ => []
        };
        return new(path, names.Select((name, index) =>
        {
            var directory = !name.TrimStart('.').Contains('.');
            return new RemoteEntry(name, RemotePath.Child(path, name), directory, false,
                directory ? 0 : 4230 + index * 915, DateTime.Today.AddHours(9).AddMinutes(24 - 8 * index),
                directory ? "rwxr-xr-x" : "rw-r--r--", "1000:1000") { IsRegularFile = !directory };
        }).ToArray(), DiskDemo.Create().SelectMany(drive => drive.Volumes)
            .FirstOrDefault(volume => path == volume.MountPoint || path.StartsWith(volume.MountPoint + "/", StringComparison.Ordinal))?.Available ?? 128L << 30);
    }
}
