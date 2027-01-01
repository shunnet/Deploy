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
        string type = entry.IsLink ? App.Translate("符号链接")
            : entry.IsDirectory ? App.Translate("文件夹") : App.Translate("文件");
        string size = entry.IsDirectory && !entry.IsLink
            ? App.Translate("未统计子项")
            : App.Format("BytesFormat", entry.Size);
        Rows =
        [
            new(PackIconKind.FolderOpenOutline, App.Translate("路径"), entry.Path),
            new(PackIconKind.FileOutline, App.Translate("类型"), type),
            new(PackIconKind.Harddisk, App.Translate("大小"), size),
            new(PackIconKind.ShieldLockOutline, App.Translate("权限"), entry.Permissions),
            new(PackIconKind.AccountOutline, App.Translate("所有者"), entry.Owner),
            new(PackIconKind.ClockOutline, App.Translate("修改时间"), entry.Modified.ToString("yyyy-MM-dd HH:mm:ss"))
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
        get => GetProperty(() => Status) ?? App.Translate("TimesShownLocalTimeZone");
        private set => SetProperty(() => Status, value);
    }

    /// <summary>通过工作台剪贴板服务写入属性，失败时保留弹窗供重试。</summary>
    /// <returns>剪贴板写入与状态反馈任务。</returns>
    async Task CopyAsync()
    {
        try
        {
            await InjectionWpf.GetService<IDesktopDialogs>().CopyAsync(Summary);
            Status = App.Translate("AllPropertiesCopied");
        }
        catch (System.Runtime.InteropServices.ExternalException)
        {
            Status = App.Translate("ClipboardUnavailableTryAgain");
        }
    }
}
