using System.Security.Cryptography;
using System.Text;

namespace Snet.Deploy;

/// <summary>用当前登录会话内的命名事件唤醒同目录工作台，不传递命令行或服务器数据。</summary>
internal sealed class DesktopInstance : IDisposable
{
    readonly EventWaitHandle signal;
    readonly bool first;
    RegisteredWaitHandle? listener;

    /// <summary>在创建主窗口前占用事件。并发启动时，首个实例可以在窗口加载后再接收信号。</summary>
    /// <param name="directory">程序所在目录。</param>
    internal DesktopInstance(string directory)
    {
        var isolation = new NamedWaitHandleOptions { CurrentUserOnly = true, CurrentSessionOnly = true };
        signal = new EventWaitHandle(false, EventResetMode.AutoReset, NameFor(directory), isolation, out first);
    }

    /// <summary>将同一路径的大小写和末尾分隔符归一化，为单实例和登录启动项生成共同标识。</summary>
    /// <param name="directory">程序所在目录。</param>
    /// <returns>不包含本机明文路径的稳定名称。</returns>
    internal static string NameFor(string directory)
    {
        string path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory)).ToUpperInvariant();
        return "Snet.Deploy." + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(path)));
    }

    /// <summary>只在发现已有实例时读取策略，偏好损坏时使用默认单实例行为。</summary>
    /// <param name="file">当前目录下的工作台配置路径。</param>
    /// <returns>已向现有窗口发送唤醒请求时返回真，当前进程应立即退出。</returns>
    internal async Task<bool> WakeExistingAsync(string file)
    {
        if (first)
            return false;
        try
        {
            var saved = await WorkbenchPreferences.LoadAsync(file, CancellationToken.None).ConfigureAwait(false);
            if (!saved.TraySettings.SingleInstance)
                return false;
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            // 已有工作台负责向用户报告配置读取异常；不在第二个进程重复读写同一工作区。
        }
        return signal.Set();
    }

    /// <summary>每个已打开的窗口均可接管唤醒，自动复位事件只通知其中一个，空闲时不占用专属线程。</summary>
    /// <param name="restore">线程池回调，宿主负责调度到界面线程。</param>
    internal void Listen(Action restore)
    {
        listener ??= ThreadPool.RegisterWaitForSingleObject(signal, (_, _) => restore(), null, Timeout.Infinite, false);
    }

    /// <summary>停止监听并释放进程间信号。</summary>
    public void Dispose()
    {
        listener?.Unregister(null);
        listener = null;
        signal.Dispose();
    }
}
