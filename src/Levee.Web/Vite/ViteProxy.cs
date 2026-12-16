using System.Net.WebSockets;
using Microsoft.AspNetCore.Http;

namespace Levee.Web.Vite;

/// <summary>
/// Development only: Vite's dev server on the host's own origin, its modules and its HMR websocket, so a page works wherever
/// the host is reached (a phone over a tunnel, not just localhost). Plain forwarding, so a web takes no proxy's package.
/// </summary>
internal sealed class ViteProxy(ViteEndpoint endpoint) : IDisposable
{
    // Hop-by-hop, or the forwarding's own to set.
    private static readonly HashSet<string> Unforwarded = new(StringComparer.OrdinalIgnoreCase)
    {
        "Host", "Connection", "Keep-Alive", "Transfer-Encoding", "Upgrade", "Proxy-Connection", "TE", "Trailer",
    };

    // Vite reads no cookie, and the site's together (the app's own beside the web's session) can outgrow the header limit
    // Vite's Node server holds to, which answers 431 for every module.
    private const string Cookie = "Cookie";

    private readonly HttpClient _http = new(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false, AutomaticDecompression = System.Net.DecompressionMethods.None })
    {
        Timeout = Timeout.InfiniteTimeSpan,
    };

    public async Task ForwardAsync(HttpContext http)
    {
        // Mapped under Vite's base, which Vite serves under too: the path is whole again.
        var target = new Uri(endpoint.Url, http.Request.PathBase + http.Request.Path + http.Request.QueryString);
        if (http.WebSockets.IsWebSocketRequest)
        {
            await RelayAsync(http, target);
            return;
        }
        using var request = new HttpRequestMessage(new HttpMethod(http.Request.Method), target);
        if (http.Request.ContentLength > 0 || http.Request.Headers.TransferEncoding.Count > 0)
        {
            request.Content = new StreamContent(http.Request.Body);
        }
        foreach (var (name, values) in http.Request.Headers)
        {
            if (!Unforwarded.Contains(name) && !string.Equals(name, Cookie, StringComparison.OrdinalIgnoreCase) && !request.Headers.TryAddWithoutValidation(name, (IEnumerable<string?>)values))
            {
                request.Content?.Headers.TryAddWithoutValidation(name, (IEnumerable<string?>)values);
            }
        }
        HttpResponseMessage response;
        try
        {
            response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, http.RequestAborted);
        }
        catch (HttpRequestException)
        {
            // Vite restarting, or not started yet: the page asks again on its next load.
            http.Response.StatusCode = StatusCodes.Status502BadGateway;
            return;
        }
        using (response)
        {
            http.Response.StatusCode = (int)response.StatusCode;
            foreach (var (name, values) in response.Headers.Concat(response.Content.Headers))
            {
                if (!Unforwarded.Contains(name))
                {
                    http.Response.Headers[name] = values.ToArray();
                }
            }
            await response.Content.CopyToAsync(http.Response.Body, http.RequestAborted);
        }
    }

    public void Dispose() => _http.Dispose();

    private static async Task RelayAsync(HttpContext http, Uri target)
    {
        using var vite = new ClientWebSocket();
        foreach (var protocol in http.WebSockets.WebSocketRequestedProtocols)
        {
            vite.Options.AddSubProtocol(protocol);
        }
        var uri = new UriBuilder(target) { Scheme = "ws" }.Uri;
        try
        {
            await vite.ConnectAsync(uri, http.RequestAborted);
        }
        catch (WebSocketException)
        {
            http.Response.StatusCode = StatusCodes.Status502BadGateway;
            return;
        }
        using var page = await http.WebSockets.AcceptWebSocketAsync(vite.SubProtocol);
        using var done = CancellationTokenSource.CreateLinkedTokenSource(http.RequestAborted);
        await Task.WhenAny(PumpAsync(page, vite, done.Token), PumpAsync(vite, page, done.Token));
        await done.CancelAsync();
    }

    private static async Task PumpAsync(WebSocket from, WebSocket to, CancellationToken ct)
    {
        var buffer = new byte[16 * 1024];
        try
        {
            while (!ct.IsCancellationRequested)
            {
                var read = await from.ReceiveAsync(buffer, ct);
                if (read.MessageType == WebSocketMessageType.Close)
                {
                    await to.CloseOutputAsync(from.CloseStatus ?? WebSocketCloseStatus.NormalClosure, from.CloseStatusDescription, CancellationToken.None);
                    return;
                }
                await to.SendAsync(buffer.AsMemory(0, read.Count), read.MessageType, read.EndOfMessage, ct);
            }
        }
        catch (Exception e) when (e is WebSocketException or OperationCanceledException)
        {
        }
    }
}
