namespace Snet.Deploy;

/// <summary>仅为可见的版本页发起一次只读请求，不占用部署操作的状态。</summary>
internal sealed partial class MainWindowModel
{
    CancellationTokenSource? versionSource;
    string? versionOutput;

    /// <summary>当前服务器所选部署包的版本记录或查询提示。</summary>
    public string VersionText
    {
        get => GetProperty(() => VersionText) ?? "";
        private set => SetProperty(() => VersionText, value);
    }

    /// <summary>切换页签、主机或部署包时取消请求并清除旧结果。</summary>
    void CancelVersionRead()
    {
        var previous = versionSource;
        versionSource = null;
        versionOutput = null;
        previous?.Cancel();
        VersionText = "";
    }

    /// <summary>解析当前及上一版的链接和版本号，兼容未部署和历史版本没有版本号的情况。</summary>
    /// <param name="output">版本脚本返回的两组路径和版本号。</param>
    /// <returns>本地化版本说明。</returns>
    static string FormatVersions(string output)
    {
        var rows = output.ReplaceLineEndings("\n").Split('\n');
        if (rows.Length != 4)
            throw new InvalidDataException(Translate("版本记录格式异常", "Invalid release information"));
        string Describe(int offset)
        {
            if (rows[offset] == "-")
                return Translate("暂无记录", "No release");
            var number = rows[offset + 1] == "-" ? Translate("版本号未知", "Unknown version") : rows[offset + 1];
            return $"{number}\n{rows[offset]}";
        }
        return $"{Translate("当前版本", "Current release")}  ·  {Describe(0)}\n\n{Translate("上一版本", "Previous release")}  ·  {Describe(2)}";
    }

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
            VersionText = FormatVersions(versionOutput = "releases/demo-002\n1.4.2\nreleases/demo-001\n1.4.1");
            return;
        }
        using var source = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        versionSource = source;
        VersionText = Translate("正在读取版本记录…", "Loading releases…");
        using var remote = new Remote(target);
        bool connecting = false;
        try
        {
            target.Validate();
            var command = Remote.Script("versions", $"base='{target.Folder}'\n");
            connecting = true;
            var output = await remote.RunAsync(command, source.Token);
            if (!source.IsCancellationRequested && versionSource == source)
                VersionText = FormatVersions(versionOutput = output);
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
