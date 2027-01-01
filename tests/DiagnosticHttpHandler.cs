using System.Net;
using System.Net.Http;

namespace Snet.Deploy;

/// <summary>仅记录匿名 GET 请求，在内存模拟状态、失联与取消，不打开套接字。</summary>
internal sealed class DiagnosticHttpHandler : HttpMessageHandler
{
    /// <summary>下一次请求的响应码。</summary>
    internal HttpStatusCode Status { get; set; } = HttpStatusCode.Forbidden;

    /// <summary>模拟调用方取消或 HTTP 超时。</summary>
    internal Func<CancellationToken, Task>? Delay { get; set; }

    /// <summary>用于断言所有请求都只发往当前 SSH 主机的首个配置端口。</summary>
    internal List<Uri> Addresses { get; } = [];

    /// <summary>拒绝非 GET 请求或携带凭据的请求，响应刻意包含不允许外泄的内容。</summary>
    /// <param name="request">受测代码构造的请求。</param>
    /// <param name="cancellationToken">本次请求取消。</param>
    /// <returns>固定的模拟响应。</returns>
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (request.Method != HttpMethod.Get || request.Headers.Authorization != null || request.Headers.Contains("Cookie"))
            throw new InvalidOperationException("Expected anonymous GET");
        Addresses.Add(request.RequestUri!);
        if (Delay != null)
            await Delay(cancellationToken);
        var message = new HttpResponseMessage(Status) { Content = new StringContent("unsafe-response") };
        message.Headers.Location = new Uri("https://redirect.invalid/");
        return message;
    }
}
