using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Levee.Http;

namespace Levee.Tests;

/// <summary>
/// A token endpoint over loopback: each request's head and whole body read and kept with the connection it came on; the first
/// connection's first request answered, every later one dropped unanswered, or answered with a Basic challenge.
/// </summary>
internal sealed class FormServer : IAsyncDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _accepting;
    private readonly bool _challenge;
    private int _connections;
    private int _requests;

    public FormServer(bool challenge = false)
    {
        _challenge = challenge;
        _listener.Start();
        _accepting = AcceptAsync();
    }

    public Uri Address => new($"http://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}/oauth/token");

    public ConcurrentQueue<(int Connection, string Form)> Forms { get; } = new();

    /// <summary>Each request's target as its request line carried it.</summary>
    public ConcurrentQueue<string> Targets { get; } = new();

    private async Task AcceptAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await _listener.AcceptTcpClientAsync(_stop.Token);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            _ = ServeAsync(client, Interlocked.Increment(ref _connections));
        }
    }

    private async Task ServeAsync(TcpClient client, int connection)
    {
        using (client)
        {
            var stream = client.GetStream();
            while (await ReadAsync(stream) is var (target, form) && form is not null)
            {
                Targets.Enqueue(target);
                Forms.Enqueue((connection, form));
                var first = Interlocked.Increment(ref _requests) == 1;
                if (!first && !_challenge)
                {
                    client.Client.Close();
                    return;
                }
                var (status, extra, body) = first ? ("200 OK", "", """{"access_token":"a","token_type":"bearer"}""") : ("401 Unauthorized", "WWW-Authenticate: Basic realm=\"t\"\r\n", "{}");
                var bytes = Encoding.UTF8.GetBytes(body);
                await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 {status}\r\n{extra}Content-Type: application/json\r\nContent-Length: {bytes.Length}\r\nConnection: keep-alive\r\n\r\n"));
                await stream.WriteAsync(bytes);
            }
        }
    }

    private static async Task<(string Target, string? Form)> ReadAsync(NetworkStream stream)
    {
        var head = new StringBuilder();
        var one = new byte[1];
        while (!head.ToString().EndsWith("\r\n\r\n", StringComparison.Ordinal))
        {
            if (await stream.ReadAsync(one) == 0)
            {
                return ("", null);
            }
            head.Append((char)one[0]);
        }
        var length = head.ToString().Split("\r\n").Select(l => l.Split(':', 2)).Where(p => p.Length == 2 && p[0].Equals("Content-Length", StringComparison.OrdinalIgnoreCase))
            .Select(p => int.Parse(p[1].Trim(), System.Globalization.CultureInfo.InvariantCulture)).FirstOrDefault();
        var body = new byte[length];
        await stream.ReadExactlyAsync(body);
        return (head.ToString().Split(' ', 3)[1], Encoding.UTF8.GetString(body));
    }

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        _listener.Stop();
        await _accepting;
        _stop.Dispose();
    }
}

/// <summary>Levee's own transport for a token endpoint: no connection reused, no challenge answered, so a form is written once.</summary>
public sealed class GrantTransportTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static HttpRequestMessage Form(Uri address, string refresh) =>
        new(HttpMethod.Post, address) { Content = new FormUrlEncodedContent([new("grant_type", "refresh_token"), new("refresh_token", refresh)]) };

    [Fact]
    public async Task Each_exchange_goes_on_a_connection_of_its_own_and_one_dropped_unanswered_is_written_once()
    {
        await using var server = new FormServer();
        using var http = new HttpClient(GrantTransport.Make());

        using var warm = await http.SendAsync(Form(server.Address, "r-0"), Ct);
        await Assert.ThrowsAsync<HttpRequestException>(() => http.SendAsync(Form(server.Address, "r-1"), Ct));

        Assert.Equal(HttpStatusCode.OK, warm.StatusCode);
        Assert.Equal([(1, "grant_type=refresh_token&refresh_token=r-0"), (2, "grant_type=refresh_token&refresh_token=r-1")], server.Forms);
    }

    [Fact]
    public async Task A_token_endpoints_path_and_query_reach_the_wire_as_written()
    {
        await using var server = new FormServer();
        using var http = new HttpClient(GrantTransport.Make());
        const string written = "/oauth/./v2/..//t%6Fken?tenant=a%2Fb&tenant=%7E";

        using var sent = await http.SendAsync(Form(TokenEndpointPath.At(server.Address, written), "r-0"), Ct);

        Assert.Equal(HttpStatusCode.OK, sent.StatusCode);
        Assert.Equal(written, Assert.Single(server.Targets));
    }

    [Fact]
    public async Task A_challenge_is_answered_to_the_caller_never_by_sending_the_form_again()
    {
        await using var server = new FormServer(challenge: true);
        using var http = new HttpClient(GrantTransport.Make());

        using var warm = await http.SendAsync(Form(server.Address, "r-0"), Ct);
        using var challenged = await http.SendAsync(Form(server.Address, "r-1"), Ct);

        Assert.Equal(HttpStatusCode.Unauthorized, challenged.StatusCode);
        Assert.Single(server.Forms, f => f.Form.EndsWith("r-1", StringComparison.Ordinal));
    }
}
