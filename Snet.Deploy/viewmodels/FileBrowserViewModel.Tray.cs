namespace Snet.Deploy;

/// <summary>托盘仅读取现有文件工作区，不扫描已结束的历史队列，不为菜单打开新连接。</summary>
internal sealed partial class FileBrowserViewModel
{
    /// <summary>只读当前传输的单行进度，托盘悬停提示不枚举已暂停的批次。</summary>
    internal TrayTaskInfo? ActiveTrayTransfer => activeTransferRow != null && transfer != null
        ? DescribeTransfer(activeTransferRow, transfer, false) : null;

    /// <summary>加入正在执行的一项和已有断点，按原始行身份区分同名文件。</summary>
    /// <param name="tasks">本次菜单的任务快照。</param>
    /// <param name="allowResume">当前主机具有已验证、空闲的连接。</param>
    internal void AppendTrayTasks(List<TrayTaskInfo> tasks, bool allowResume)
    {
        if (ActiveTrayTransfer is { } running)
            tasks.Add(running);
        foreach (var row in checkpoints.Keys)
            if (row.Paused && row != activeTransferRow)
                tasks.Add(DescribeTransfer(row, null, allowResume && Editable));
    }

    /// <summary>复用进度环与限频采样的速率，区分预检、正常传输、暂停保存和取消。</summary>
    /// <param name="row">正在传输或暂停的原始条目。</param>
    /// <param name="operation">当前传输批次，已暂停时为空。</param>
    /// <param name="allowResume">是否允许进入磁盘页继续该项。</param>
    /// <returns>不含目录或本机完整路径的任务信息。</returns>
    internal TrayTaskInfo DescribeTransfer(TransferRowViewModel row, UiCancellation? operation, bool allowResume)
    {
        var progress = row.Progress;
        bool running = operation is { IsCancellationRequested: false } && !Paused;
        string stage = operation == null ? Translate("已暂停", "Paused") :
            operation.IsCancellationRequested ? Translate("正在取消", "Cancelling") :
            Paused ? Translate("正在暂停", "Pausing") :
            row.State != "running" ? row.Status :
            progress == null ? Translate("预检中", "Checking") :
            row.LocalDestination == null ? Translate("上传", "Uploading") : Translate("下载", "Downloading");
        string name = row.Name;
        if (row.Folder && progress is { Name.Length: > 0 } && Path.GetFileName(progress.Name) is { Length: > 0 } file && name != file)
            name += " / " + file;
        return new TrayTaskInfo(target, false, name, stage,
            progress is { Total: > 0 } ? (int)row.Percent : null,
            progress != null ? TrayTaskInfo.SizeText(progress.Completed, progress.Total) : row.Size,
            running ? Speed : "", running, allowResume, running)
        {
            Row = row,
            Operation = operation
        };
    }

    /// <summary>用批次与行引用二次核对，旧菜单不得向后续文件发出暂停或取消指令。</summary>
    /// <param name="task">打开菜单时的任务快照。</param>
    /// <param name="action">暂停或取消命令。</param>
    internal void ControlTrayTransfer(TrayTaskInfo task, string action)
    {
        if (Paused || !task.MatchesTransfer(target, transfer, activeTransferRow))
            return;
        if (action == "pause" && task.CanPause || action == "cancel" && task.CanCancel)
            ManageQueue(action);
    }
}
