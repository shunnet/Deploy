using MaterialDesignThemes.Wpf;
using Snet.Windows.Core.handler;

namespace Snet.Deploy;

/// <summary>展示文件、目录或符号链接的只读快照，支持一次复制全部属性。</summary>
internal sealed class RemotePropertiesViewModel : BindNotify
{
    /// <summary>将当前 SFTP 条目转换为本地化的属性清单，不跟随符号链接或递归统计。</summary>
    /// <param name="entry">目录列表中选中的条目。</param>
    public RemotePropertiesViewModel(RemoteEntry entry)
    {
        Name = entry.Name;
        string type = entry.IsLink ? Translate("符号链接", "Symbolic link")
            : entry.IsDirectory ? Translate("文件夹", "Folder") : Translate("文件", "File");
        string size = entry.IsDirectory && !entry.IsLink
            ? Translate("未统计子项", "Contents not counted")
            : Translate($"{entry.Size:N0} 字节", $"{entry.Size:N0} bytes");
        Rows =
        [
            new(PackIconKind.FolderOpenOutline, Translate("路径", "Path"), entry.Path),
            new(PackIconKind.FileOutline, Translate("类型", "Type"), type),
            new(PackIconKind.Harddisk, Translate("大小", "Size"), size),
            new(PackIconKind.ShieldLockOutline, Translate("权限", "Permissions"), entry.Permissions),
            new(PackIconKind.AccountOutline, Translate("所有者", "Owner"), entry.Owner),
            new(PackIconKind.ClockOutline, Translate("修改时间", "Modified"), entry.Modified.ToString("yyyy-MM-dd HH:mm:ss"))
        ];
        CopyCommand = new AsyncRelayCommand(CopyAsync);
    }

    /// <summary>当前条目的名称。</summary>
    public string Name { get; }

    /// <summary>属性显示顺序与复制内容保持一致。</summary>
    public IReadOnlyList<RemotePropertyRow> Rows { get; }

    /// <summary>属性间使用换行，列间使用制表符，便于粘贴到表格。</summary>
    public string Summary => string.Join(Environment.NewLine, Rows.Select(row => $"{row.Label}\t{row.Value}"));

    /// <summary>将全部属性作为纯文本复制。</summary>
    public IAsyncRelayCommand CopyCommand { get; }

    /// <summary>复制反馈或当前时间显示方式。</summary>
    public string Status
    {
        get => GetProperty(() => Status) ?? Translate("修改时间使用本机时区。", "Times are shown in your local time zone.");
        private set => SetProperty(() => Status, value);
    }

    /// <summary>通过工作台剪贴板服务写入属性，失败时保留弹窗供重试。</summary>
    /// <returns>剪贴板写入与状态反馈任务。</returns>
    async Task CopyAsync()
    {
        try
        {
            await InjectionWpf.GetService<IDesktopDialogs>().CopyAsync(Summary);
            Status = Translate("已复制全部属性。", "All properties copied.");
        }
        catch (System.Runtime.InteropServices.ExternalException)
        {
            Status = Translate("剪贴板不可用，请重试。", "Clipboard unavailable. Try again.");
        }
    }
}
