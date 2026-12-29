using System.Diagnostics;
using Renci.SshNet;

namespace Snet.Deploy;

/// <summary>记录单个部署包的 SFTP 写入应答。直接由 SSH.NET 通知，不经过界面队列或本地读文件进度。</summary>
internal sealed class UploadProgress : IProgress<UploadFileProgressReport>
{
    readonly object gate = new();
    long acknowledged;
    long lastResponse;

    /// <summary>服务器已确认的累计字节数，乱序回调不会导致进度倒退。</summary>
    internal long Bytes
    {
        get { lock (gate) return acknowledged; }
    }

    /// <summary>记录当前上传收到的写入应答，回调中不更新界面。</summary>
    /// <param name="value">SSH.NET 收到成功状态后提供的累计字节数。</param>
    public void Report(UploadFileProgressReport value) => Acknowledge((long)value.TotalBytesUploaded);

    /// <summary>仅用比之前更多的已确认字节续期，避免重复通知掩盖停滞。</summary>
    /// <param name="bytes">本包累计确认的字节数。</param>
    internal void Acknowledge(long bytes)
    {
        lock (gate)
        {
            if (bytes <= acknowledged)
                return;
            lastResponse = Stopwatch.GetTimestamp();
            acknowledged = bytes;
        }
    }

    /// <summary>判断当前包是否仍在收到有效写入确认。无应答或超过宽限期时不能证明连接存活。</summary>
    /// <param name="window">允许距离最新一次确认的时间。</param>
    /// <returns>是否有近期的远程应答。</returns>
    internal bool HasRecentResponse(TimeSpan window)
    {
        lock (gate)
            return acknowledged > 0 && Stopwatch.GetElapsedTime(lastResponse) < window;
    }
}
