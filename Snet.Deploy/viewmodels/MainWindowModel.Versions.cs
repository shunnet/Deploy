namespace Snet.Deploy;

/// <summary>仅为可见的版本页发起一次只读请求，不占用部署操作的状态。</summary>
internal sealed partial class MainWindowModel
{
    UiCancellation? versionSource;

    /// <summary>当前服务的两个版本槽位，重新读取时先清空，避免显示其他包的目录。</summary>
    public IReadOnlyList<ReleaseRecord> ReleaseItems
    {
        get => GetProperty(() => ReleaseItems) ?? [];
        private set
        {
            SetProperty(() => ReleaseItems, value);
            OnPropertyChanged(nameof(VersionText));
            OnPropertyChanged(nameof(CanRestoreRelease));
        }
    }

    /// <summary>必须读取到上一版本的目录才允许从当前页面回滚。</summary>
    public bool CanRestoreRelease => ReleaseItems is [_, { HasRelease: true }];

    /// <summary>当前服务器所选部署包的可复制版本记录或查询提示。</summary>
    public string VersionText
    {
        get => ReleaseItems.Count == 0 ? GetProperty(() => VersionText) ?? ""
            : string.Join("\n\n", ReleaseItems.Select(item => item.Description));
        private set => SetProperty(() => VersionText, value);
    }

    /// <summary>切换页签、主机或部署包时取消请求并清除旧结果。</summary>
    void CancelVersionRead()
    {
        var previous = versionSource;
        versionSource = null;
        ReleaseItems = [];
        UiCancellation.Request(previous);
        VersionText = "";
    }

    /// <summary>仅在脚本响应完整时同时替换当前版本与上一版本。</summary>
    /// <param name="output">所属主机和部署包已经校验的版本脚本输出。</param>
    internal void ShowReleases(string output) => ReleaseItems = ReleaseRecord.Parse(output);

    /// <summary>验证目标和连接后读取版本，过期响应不能更新当前页面。</summary>
    /// <param name="target">当前选中的服务目标。</param>
    /// <returns>读取并显示版本记录的任务。</returns>
    async Task LoadVersionsAsync(Target target)
    {
        if (closing || !VersionsVisible || !ReferenceEquals(Current, target))
            return;
        CancelVersionRead();
        if (active.ContainsKey(target) && target.State is "部署中" or "回滚中")
        {
            VersionText = Translate("操作结束后自动读取版本记录…", "Releases will load when this operation finishes…");
            return;
        }
        if (preview)
        {
            ShowReleases("releases/demo-002\n1.4.2\nreleases/demo-001\n1.4.1");
            return;
        }
        await using var source = new UiCancellation(lifetime.Token);
        versionSource = source;
        VersionText = Translate("正在读取版本记录…", "Loading releases…");
        await using var remote = new Remote(target);
        bool connecting = false;
        try
        {
            target.Validate();
            var command = Remote.Script("versions", $"base='{target.Folder}'\n");
            connecting = true;
            var output = await remote.RunAsync(command, source.Token);
            if (!source.IsCancellationRequested && versionSource == source)
                ShowReleases(output);
        }
        catch (Exception) when (source.IsCancellationRequested) { }
        catch (Exception error)
        {
            if (connecting && !remote.IsConnected)
            {
                target.SshVerified = false;
                if (!active.ContainsKey(target))
                    target.State = "离线";
                VersionText = "";
                UpdateRow(target);
                NotifyDetails();
            }
            else
                VersionText = Translate("版本读取失败，请检查部署目录和权限后重新打开此页。", "Check the deployment directory and permissions, then reopen this tab.");
            Log(target.Name + " · " + error.Message, "Error", target: target);
        }
        finally
        {
            if (versionSource == source)
                versionSource = null;
        }
    }
}
