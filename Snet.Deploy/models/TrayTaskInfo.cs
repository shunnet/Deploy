namespace Snet.Deploy;

/// <summary>菜单打开时的任务快照，操作时还须核对目标与任务实例。</summary>
/// <param name="Server">任务所属服务器。</param>
/// <param name="IsDeployment">是否为程序部署。</param>
/// <param name="Name">当前部署包或文件名。</param>
/// <param name="Stage">当前阶段或方向。</param>
/// <param name="Percent">真实进度，尚无总量时为空。</param>
/// <param name="Size">已传输大小及总大小。</param>
/// <param name="Speed">速率、剩余时间或校验提示。</param>
/// <param name="CanPause">是否可以暂停当前批次。</param>
/// <param name="CanResume">是否可进入磁盘页继续该条目。</param>
/// <param name="CanCancel">是否可以停止当前批次。</param>
internal sealed record TrayTaskInfo(Target Server, bool IsDeployment, string Name, string Stage, int? Percent,
    string Size, string Speed, bool CanPause, bool CanResume, bool CanCancel)
{
    /// <summary>发起操作时的取消源，仅做身份比较，防止旧菜单停止新任务。</summary>
    internal UiCancellation? Operation { get; init; }

    /// <summary>暂停的原始队列行，继续时不可改用其他条目。</summary>
    internal TransferRowViewModel? Row { get; init; }

    /// <summary>服务器使用记录类型，必须按引用核对任务，避免相同配置、同名文件或下一批误触发。</summary>
    /// <param name="server">正在使用的服务器实例。</param>
    /// <param name="operation">当前传输批次。</param>
    /// <param name="row">当前传输条目。</param>
    /// <returns>三个身份均未变化且尚未取消时返回真。</returns>
    internal bool MatchesTransfer(Target server, UiCancellation? operation, TransferRowViewModel? row) =>
        ReferenceEquals(Server, server) && operation is { IsCancellationRequested: false } &&
        operation == Operation && row != null && row == Row;

    /// <summary>统一显示文件、目录和部署包的实际字节进度。</summary>
    /// <param name="completed">已确认的字节数。</param>
    /// <param name="total">本次传输的总字节数。</param>
    /// <returns>已传输大小和文件总量。</returns>
    internal static string SizeText(long completed, long total) =>
        FileBrowserViewModel.SizeText(completed) + " / " + FileBrowserViewModel.SizeText(total);

    /// <summary>按实际应答和计时计算本包速率，上传通道成功返回前最多显示 99%。</summary>
    /// <param name="upload">本包的 SFTP 应答进度，预检、构建及安装阶段传空。</param>
    /// <returns>本包百分比、大小和含剩余时间的平均速率。</returns>
    internal static (int? Percent, string Size, string Speed) DescribeUpload(UploadProgress? upload)
    {
        if (upload?.Total is not long total || total <= 0)
            return (null, "", "");
        long completed = upload.Bytes;
        return ((int)Math.Clamp(completed * 100d / total, 0, 99), SizeText(completed, total),
            FileBrowserViewModel.TransferSpeed(completed, total, upload.AverageRate(completed)));
    }
}
