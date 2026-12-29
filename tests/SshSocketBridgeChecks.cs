using System.Net;
using System.Net.Sockets;
using System.Text;
using Renci.SshNet;
using Snet.Deploy;

/// <summary>使用两个临时回环端点验证 SSH 本机交接，不建立外部连接或读取用户配置。</summary>
internal static class SshSocketBridgeChecks
{
    /// <summary>验证直连判定、取消、票据校验、原始数据传输及各阶段的资源回收。</summary>
    /// <param name="check">测试宿主提供的断言和结果报告委托。</param>
    /// <returns>全部本机套接字检查完成的任务。</returns>
    internal static async Task RunAsync(Action<bool, string> check)
    {
        var host = IPAddress.Loopback.ToString();
        using var direct = await SshSocketBridge.OpenAsync(host, 22, CancellationToken.None);
        check(direct == null && !SshSocketBridge.RequiresBridge(IPAddress.IPv6Loopback),
            "Loopback addresses keep the direct SSH transport");
        var cancelled = new CancellationToken(true);
        try
        {
            using var unused = await SshSocketBridge.OpenAsync(host, 22, cancelled);
            throw new InvalidOperationException("Bridge creation ignored cancellation");
        }
        catch (OperationCanceledException ex) when (ex.CancellationToken == cancelled)
        {
            check(true, "Bridge cancellation is preserved before connection setup");
        }
        foreach (string scenario in new[] { "unused", "partial", "wrong ticket", "wrong target", "client EOF", "server EOF", "dispose" })
            await CheckRelayAsync(scenario, check);
    }

    /// <summary>每种行为使用独立的上游、回环监听及一次性票据，限制单次等待时间。</summary>
    /// <param name="scenario">握手中断或传输结束的触发方式。</param>
    /// <param name="check">验证交接结果的断言委托。</param>
    /// <returns>本次交接及关闭验证任务。</returns>
    static async Task CheckRelayAsync(string scenario, Action<bool, string> check)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var token = timeout.Token;
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start(1);
        var endpoint = (IPEndPoint)listener.LocalEndpoint;
        using var upstream = SshSocketBridge.CreateClient(endpoint.Address);
        await upstream.ConnectAsync(endpoint.Address, endpoint.Port, token);
        using var peer = await listener.AcceptTcpClientAsync(token);
        listener.Stop();
        var server = peer.GetStream();
        var target = new Target { Host = endpoint.Address.ToString(), Port = endpoint.Port };
        using var bridge = new SshSocketBridge(upstream, target.Host, target.Port);
        if (scenario == "unused")
        {
            bridge.Dispose();
            await bridge.Completion.WaitAsync(token);
            check(await ClosedAsync(server, token), "Unused bridge releases the upstream and stops accepting");
            return;
        }

        using var auth = new NoneAuthenticationMethod(target.User);
        var info = bridge.Connection(target, auth);
        if (info.ProxyType != ProxyTypes.Http || info.ProxyHost != target.Host || info.Host != target.Host ||
            info.Port != target.Port || info.ProxyPort == target.Port || string.IsNullOrEmpty(info.ProxyPassword))
            throw new InvalidOperationException("Unexpected local bridge endpoint or ticket");
        using var local = new TcpClient(AddressFamily.InterNetwork);
        await local.ConnectAsync(IPAddress.Loopback, info.ProxyPort, token);
        var client = local.GetStream();
        var ticket = info.ProxyPassword;
        if (scenario == "wrong ticket")
            ticket = (ticket[0] == '0' ? "1" : "0") + ticket[1..];
        var host = scenario == "wrong target" ? "127.0.0.2" : target.Host;
        var proof = Convert.ToBase64String(Encoding.ASCII.GetBytes($"{info.ProxyUsername}:{ticket}"));
        var header = Encoding.ASCII.GetBytes(FormattableString.Invariant(
            $"CONNECT {host}:{target.Port} HTTP/1.0\r\nProxy-Authorization: Basic {proof}\r\n\r\n"));
        await client.WriteAsync(header.AsMemory(0, 8), token);
        if (scenario == "partial")
            bridge.Dispose();
        else
            await client.WriteAsync(header.AsMemory(8), token);
        if (scenario is "partial" or "wrong ticket" or "wrong target")
        {
            await bridge.Completion.WaitAsync(token);
            check(await ClosedAsync(client, token) && await ClosedAsync(server, token),
                $"SSH bridge closes both endpoints without forwarding bytes on {scenario}");
            return;
        }

        var response = "HTTP/1.0 200 OK\r\n\r\n"u8.ToArray();
        var received = new byte[response.Length];
        await client.ReadExactlyAsync(received, token);
        if (!received.SequenceEqual(response))
            throw new InvalidOperationException("Bridge handshake was not acknowledged");
        if (scenario == "client EOF")
        {
            var outbound = new byte[8193];
            var inbound = new byte[32771];
            new Random(1).NextBytes(outbound);
            new Random(2).NextBytes(inbound);
            var atServer = new byte[outbound.Length];
            var atClient = new byte[inbound.Length];
            await Task.WhenAll(client.WriteAsync(outbound, token).AsTask(), server.WriteAsync(inbound, token).AsTask(),
                server.ReadExactlyAsync(atServer, token).AsTask(), client.ReadExactlyAsync(atClient, token).AsTask());
            check(atServer.SequenceEqual(outbound) && atClient.SequenceEqual(inbound),
                "SSH bridge preserves concurrent binary payloads larger than the receive window in both directions");
            local.Client.Shutdown(SocketShutdown.Send);
        }
        else if (scenario == "server EOF")
            peer.Client.Shutdown(SocketShutdown.Send);
        else
            bridge.Dispose();
        await bridge.Completion.WaitAsync(token);
        check(await ClosedAsync(client, token) && await ClosedAsync(server, token),
            $"SSH bridge releases both endpoints after {scenario}");
    }

    /// <summary>只接受正常 EOF 或对端关闭导致的重置，超时和收到意外数据均视为失败。</summary>
    /// <param name="stream">仍由测试端持有的已连接流。</param>
    /// <param name="token">等待远端关闭的时间限制。</param>
    /// <returns>确认对端已关闭且没有多余数据时返回真。</returns>
    static async Task<bool> ClosedAsync(NetworkStream stream, CancellationToken token)
    {
        try
        {
            return await stream.ReadAsync(new byte[1], token) == 0;
        }
        catch (IOException ex) when (ex.InnerException is SocketException
            { SocketErrorCode: SocketError.ConnectionReset or SocketError.ConnectionAborted })
        {
            return true;
        }
    }
}
