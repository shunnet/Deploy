using System.Net;
using System.Net.Sockets;
using System.Text;
using Renci.SshNet;

namespace Snet.Deploy;

/// <summary>
/// 仅在巨型帧路径上限制本次 SSH 连接的收发大小。SSH.NET 不公开套接字工厂，
/// 通过一次性回环连接转交已连接的固定目标，主机指纹及登录仍由 SSH.NET 端到端处理。
/// </summary>
internal sealed class SshSocketBridge : IDisposable
{
    const int StandardMtu = 1500;
    const int SafeMtu = 1400;
    // Windows SDK ws2ipdef.h 中 IP_MTU / IPV6_MTU 和 IP_USER_MTU / IPV6_USER_MTU 的值。
    const SocketOptionName PathMtu = (SocketOptionName)73;
    const SocketOptionName UserMtu = (SocketOptionName)76;
    readonly TcpListener listener = new(IPAddress.Loopback, 0) { ExclusiveAddressUse = true };
    readonly TcpClient upstream;
    readonly string ticket = Guid.NewGuid().ToString("N");
    readonly int port;
    readonly CancellationTokenSource lifetime = new(TimeSpan.FromSeconds(8));
    int disposed;

    /// <summary>绑定独占的本机临时端口，每个连接只接收一次带随机凭据的握手。</summary>
    /// <param name="client">已连接到用户选定主机的专用套接字。</param>
    /// <param name="host">SSH.NET 使用的原始目标名。</param>
    /// <param name="targetPort">原始 SSH 端口。</param>
    internal SshSocketBridge(TcpClient client, string host, int targetPort)
    {
        upstream = client;
        try
        {
            listener.Start(1);
            port = ((IPEndPoint)listener.LocalEndpoint).Port;
            Completion = RelayAsync(host, targetPort);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    /// <summary>传输双方均已退出的通知，供隔离测试验证关闭和资源回收。</summary>
    internal Task Completion { get; }

    /// <summary>查询到目标的实际路由。UDP 仅在本机选择路径，不发送数据包。</summary>
    /// <param name="address">已经解析的目标地址。</param>
    /// <returns>只有确认路径 MTU 超过标准以太网时才启用兼容模式。</returns>
    internal static bool RequiresBridge(IPAddress address)
    {
        if (!OperatingSystem.IsWindows() || IPAddress.IsLoopback(address))
            return false;
        try
        {
            using var probe = new Socket(address.AddressFamily, SocketType.Dgram, ProtocolType.Udp);
            probe.Connect(address, 1);
            return (int)probe.GetSocketOption(Level(address), PathMtu)! > StandardMtu;
        }
        catch (SocketException)
        {
            // 无法读取路径 MTU 时保留原来的 SSH 直连行为。
            return false;
        }
    }

    /// <summary>选择 IPv4 或 IPv6 对应的 Windows 套接字选项层。</summary>
    /// <param name="address">当前连接的目标地址。</param>
    /// <returns>套接字 IP 协议层。</returns>
    static SocketOptionLevel Level(IPAddress address) =>
        address.AddressFamily == AddressFamily.InterNetworkV6 ? SocketOptionLevel.IPv6 : SocketOptionLevel.IP;

    /// <summary>在握手之前同时约束接收窗口和发送 MTU。仅限制本机发送无法避免对端返回大报文。</summary>
    /// <param name="address">本次连接使用的 IP 地址。</param>
    /// <returns>尚未连接、由调用方负责释放的专用 TCP 客户端。</returns>
    internal static TcpClient CreateClient(IPAddress address)
    {
        var client = new TcpClient(address.AddressFamily);
        try
        {
            client.NoDelay = true;
            client.ReceiveBufferSize = SafeMtu;
            if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041))
                client.Client.SetSocketOption(Level(address), UserMtu, SafeMtu);
            return client;
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }

    /// <summary>在普通路径上直接返回空值，巨型帧路径提前连接原始主机，绝不按回环请求选择目标。</summary>
    /// <param name="host">已配置的主机名或 IP。</param>
    /// <param name="targetPort">已配置的 SSH 端口。</param>
    /// <param name="token">取消本次连接。</param>
    /// <returns>需要分段时由会话持有的中继，普通连接返回空值。</returns>
    internal static async Task<SshSocketBridge?> OpenAsync(string host, int targetPort, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(8));
        try
        {
            IPAddress[] addresses = IPAddress.TryParse(host, out var ip)
                ? [ip] : await Dns.GetHostAddressesAsync(host, timeout.Token).ConfigureAwait(false);
            SocketException? failure = null;
            foreach (var address in addresses)
            {
                timeout.Token.ThrowIfCancellationRequested();
                if (!RequiresBridge(address))
                    return null;
                var client = CreateClient(address);
                try
                {
                    await client.ConnectAsync(address, targetPort, timeout.Token).ConfigureAwait(false);
                    return new SshSocketBridge(client, host, targetPort);
                }
                catch (SocketException ex)
                {
                    client.Dispose();
                    failure = ex;
                }
                catch
                {
                    client.Dispose();
                    throw;
                }
            }
            throw failure ?? new SocketException((int)SocketError.HostNotFound);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            throw new TimeoutException(Translate("连接 SSH 服务器超时。", "The SSH server connection timed out."));
        }
    }

    /// <summary>为原始服务器配置一次性本机交接，SSH 用户凭据不会作为回环凭据。</summary>
    /// <param name="target">包含原始服务器地址和用户名的目标。</param>
    /// <param name="auth">SSH.NET 登录方式。</param>
    /// <returns>使用本地临时端口的 SSH.NET 连接信息。</returns>
    internal ConnectionInfo Connection(Target target, AuthenticationMethod auth) =>
        new(target.Host, target.Port, target.User, ProxyTypes.Http, IPAddress.Loopback.ToString(), port, "snet", ticket, auth);

    /// <summary>只接受本次 SSH.NET 的固定 CONNECT 头。校验后仅转发原始 SSH 字节，不解析或改写消息。</summary>
    /// <param name="host">本次交接的原始主机名。</param>
    /// <param name="targetPort">原始 SSH 端口。</param>
    /// <returns>回环认证及双向转发的生命周期任务。</returns>
    async Task RelayAsync(string host, int targetPort)
    {
        try
        {
            var token = lifetime.Token;
            using var local = await listener.AcceptTcpClientAsync(token).ConfigureAwait(false);
            listener.Stop();
            local.NoDelay = true;
            var stream = local.GetStream();
            var proof = Convert.ToBase64String(Encoding.ASCII.GetBytes("snet:" + ticket));
            var header = Encoding.ASCII.GetBytes(FormattableString.Invariant(
                $"CONNECT {host}:{targetPort} HTTP/1.0\r\nProxy-Authorization: Basic {proof}\r\n\r\n"));
            var request = new byte[header.Length];
            await stream.ReadExactlyAsync(request, token).ConfigureAwait(false);
            if (!request.AsSpan().SequenceEqual(header))
                return;
            await stream.WriteAsync("HTTP/1.0 200 OK\r\n\r\n"u8.ToArray(), token).ConfigureAwait(false);
            lifetime.CancelAfter(Timeout.InfiniteTimeSpan);
            var remote = upstream.GetStream();
            var send = stream.CopyToAsync(remote, token);
            var receive = remote.CopyToAsync(stream, token);
            await Task.WhenAny(send, receive).ConfigureAwait(false);
            local.Dispose();
            upstream.Dispose();
            await Task.WhenAll(send, receive).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException or ObjectDisposedException)
        {
            // 关闭另一端唤醒 SSH.NET，让其报告连接中断或取消；不重发任何数据。
        }
        finally { Dispose(); }
    }

    /// <summary>同时打断尚未完成的交接和双向复制，防止退出后仍有后台连接。</summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0)
            return;
        lifetime.Cancel();
        lifetime.Dispose();
        listener.Stop();
        upstream.Dispose();
    }
}
