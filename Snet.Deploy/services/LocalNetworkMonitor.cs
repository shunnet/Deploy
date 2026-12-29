using System.Collections.Concurrent;
using System.ComponentModel;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Windows.Threading;

namespace Snet.Deploy;

/// <summary>根据 Windows 网卡变化加速识别本地断线。无法确认路由或链路状态时由 SSH 心跳判断。</summary>
internal sealed class LocalNetworkMonitor : IDisposable
{
    readonly Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
    readonly ConcurrentDictionary<Guid, string> adapters = new();
    readonly Action<Guid> linkLost;
    volatile bool disposed;
    int pending;

    /// <summary>订阅本机网络变化，不依赖系统整体是否仍有可用网络。</summary>
    /// <param name="linkLost">在创建线程报告已明确断开的心跳标识。</param>
    public LocalNetworkMonitor(Action<Guid> linkLost)
    {
        this.linkLost = linkLost;
        try
        {
            NetworkChange.NetworkAddressChanged += OnChanged;
            NetworkChange.NetworkAvailabilityChanged += OnChanged;
        }
        catch (Exception error) when (error is Win32Exception or NotSupportedException)
        {
            Dispose();
        }
    }

    /// <summary>仅为已建立心跳的数字 IP 记录出口网卡，不解析域名或发送数据。</summary>
    /// <param name="watchId">本次心跳唯一标识，重连后由新标识接替。</param>
    /// <param name="host">已连接的服务器地址。</param>
    public void Track(Guid watchId, string host)
    {
        if (disposed || !IPAddress.TryParse(host, out var address) || IPAddress.IsLoopback(address) ||
            !adapters.TryAdd(watchId, ""))
            return;
        _ = Task.Run(() =>
        {
            try
            {
                using var route = new Socket(address.AddressFamily, SocketType.Dgram, ProtocolType.Udp);
                route.Connect(address, 1);
                if (route.LocalEndPoint is IPEndPoint local)
                {
                    var sources = NetworkInterface.GetAllNetworkInterfaces()
                        .Where(nic => nic.OperationalStatus == OperationalStatus.Up)
                        .SelectMany(nic => nic.GetIPProperties().UnicastAddresses.Select(ip => (nic.Id, ip.Address)));
                    if (MatchSource(local.Address, sources) is { } id)
                    {
                        // 只替换仍在跟踪的占位值，不能重新添加已取消的会话。
                        adapters.TryUpdate(watchId, id, "");
                        return;
                    }
                }
            }
            catch (Exception error) when (error is Win32Exception or NotSupportedException)
            {
                // 网卡移除或没有路由时无法可靠获取本地地址。
            }
            Remove(watchId);
        });
    }

    /// <summary>只接受唯一匹配本地源地址的网卡，避免多网卡同地址时误报。</summary>
    /// <param name="source">系统为该目标选择的本地地址。</param>
    /// <param name="addresses">当前在线网卡标识和单播地址。</param>
    /// <returns>唯一匹配的网卡标识，无法判断时返回空值。</returns>
    internal static string? MatchSource(IPAddress source, IEnumerable<(string Id, IPAddress Address)> addresses)
    {
        string? result = null;
        foreach (var (id, address) in addresses)
        {
            if (!source.Equals(address))
                continue;
            if (result != null && result != id)
                return null;
            result = id;
        }
        return result;
    }

    /// <summary>合并同一轮网络变化事件，在后台核对原始出口，不让备用网卡改变判断。</summary>
    /// <param name="sender">系统事件源。</param>
    /// <param name="args">地址或网络可用性变化通知。</param>
    void OnChanged(object? sender, EventArgs args)
    {
        if (disposed || adapters.IsEmpty || Interlocked.Exchange(ref pending, 1) != 0)
            return;
        _ = CheckLinksAsync();
    }

    /// <summary>等待 Windows 更新网卡状态，再交由界面线程核对心跳是否仍有效。</summary>
    /// <returns>本轮网卡状态检查任务。</returns>
    async Task CheckLinksAsync()
    {
        await Task.Delay(100).ConfigureAwait(false);
        Interlocked.Exchange(ref pending, 0);
        if (disposed || adapters.IsEmpty)
            return;
        try
        {
            var watched = adapters.ToArray();
            var links = NetworkInterface.GetAllNetworkInterfaces().Select(nic => (nic.Id, nic.OperationalStatus));
            var lost = FindLost(watched, links);
            if (lost.Length == 0 || disposed)
                return;
            _ = dispatcher.InvokeAsync(() =>
            {
                foreach (var id in lost)
                    if (!disposed && adapters.TryRemove(id, out _))
                        linkLost(id);
            });
        }
        catch (Exception error) when (error is Win32Exception or NotSupportedException)
        {
            // 获取本地状态失败不等同于远端断线。
        }
    }

    /// <summary>只报告已知出口明确掉线的会话，不根据其他接口或不完整的快照猜测。</summary>
    /// <param name="watched">本次检查开始前已跟踪的会话和网卡标识。</param>
    /// <param name="links">本机各网卡的最新链路状态。</param>
    /// <returns>待通知的心跳标识。</returns>
    internal static Guid[] FindLost(IEnumerable<KeyValuePair<Guid, string>> watched, IEnumerable<(string Id, OperationalStatus Status)> links)
    {
        var down = links.Where(link => link.Status is OperationalStatus.Down or OperationalStatus.LowerLayerDown or OperationalStatus.NotPresent)
            .Select(link => link.Id).ToHashSet();
        return watched.Where(pair => pair.Value.Length != 0 && down.Contains(pair.Value)).Select(pair => pair.Key).ToArray();
    }

    /// <summary>取消指定会话的监视，包括正在后台确认的路由。</summary>
    /// <param name="watchId">不再使用的心跳标识。</param>
    public void Remove(Guid watchId) => adapters.TryRemove(watchId, out _);

    /// <summary>移除静态网络事件订阅，使已排队的旧通知立即失效。</summary>
    public void Dispose()
    {
        if (disposed)
            return;
        disposed = true;
        NetworkChange.NetworkAddressChanged -= OnChanged;
        NetworkChange.NetworkAvailabilityChanged -= OnChanged;
        adapters.Clear();
    }
}
