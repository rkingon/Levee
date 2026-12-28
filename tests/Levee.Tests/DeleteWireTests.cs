using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Levee.Generated;
using Levee.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Levee.Tests;

internal sealed partial class Vendor
{
    [ProviderAction("hook.unhook", Acts.Idempotently)]
    public Task<Result<Unit>> UnhookAsync(string id, CancellationToken ct) =>
        vendor.SendAsync<Unit>(ProviderRequest.Delete("hooks", new Unhook(id)), ct);

    [ProviderAction("hook.unhook_content", Acts.Idempotently)]
    public Task<Result<Unit>> UnhookContentAsync(byte[] bytes, CancellationToken ct) =>
        vendor.SendAsync<Unit>(ProviderRequest.Delete("hooks", ProviderContent.Bytes("application/xml", bytes)), ct);
}

internal sealed record Unhook(string HookId);

/// <summary>
/// A vendor on a real socket, so what's checked is the request as it reached the wire: each one's request line, headers
/// and body read whole by its Content-Length, answered in turn by the statuses it was given.
/// </summary>
internal sealed class RecordingServer : IAsyncDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _stop = new();
    private readonly ConcurrentQueue<HttpStatusCode> _answers;
    private readonly ConcurrentBag<(TcpClient Client, Task Serving)> _connections = [];
    private readonly Task _accepting;

    public RecordingServer(params HttpStatusCode[] answers)
    {
        _answers = new(answers);
        _listener.Start();
        _accepting = AcceptAsync();
    }

    public Uri Address => new($"http://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}/v1/");

    public ConcurrentQueue<Arrived> Received { get; } = new();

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
            _connections.Add((client, ServeAsync(client)));
        }
    }

    private async Task ServeAsync(TcpClient client)
    {
        using (client)
        {
            var stream = client.GetStream();
            while (await ReadHeadAsync(stream) is { } head)
            {
                var lines = head.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
                var headers = lines.Skip(1).Select(l => l.Split(':', 2)).ToDictionary(p => p[0].Trim(), p => p[1].Trim(), StringComparer.OrdinalIgnoreCase);
                var body = new byte[headers.TryGetValue("Content-Length", out var length) ? int.Parse(length, System.Globalization.CultureInfo.InvariantCulture) : 0];
                await stream.ReadExactlyAsync(body);
                var request = lines[0].Split(' ');
                Received.Enqueue(new(request[0], request[1], headers, body));
                var status = _answers.TryDequeue(out var next) ? next : HttpStatusCode.NoContent;
                await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 {(int)status} {status}\r\nContent-Length: 0\r\nConnection: keep-alive\r\n\r\n"));
            }
        }
    }

    private static async Task<string?> ReadHeadAsync(NetworkStream stream)
    {
        var head = new StringBuilder();
        var one = new byte[1];
        while (!head.ToString().EndsWith("\r\n\r\n", StringComparison.Ordinal))
        {
            if (await stream.ReadAsync(one) == 0)
            {
                return null;
            }
            head.Append((char)one[0]);
        }
        return head.ToString();
    }

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        _listener.Stop();
        await _accepting;
        // A keep-alive connection waits on its next request until it's closed.
        foreach (var (client, _) in _connections)
        {
            client.Dispose();
        }
        foreach (var (_, serving) in _connections)
        {
            try
            {
                await serving;
            }
            catch (Exception e) when (e is IOException or ObjectDisposedException or SocketException)
            {
            }
        }
        _stop.Dispose();
    }
}

internal sealed record Arrived(string Method, string Path, IReadOnlyDictionary<string, string> Headers, byte[] Body);

/// <summary>A DELETE with a body sends it, its Content-Type and its Content-Length, on its first attempt and on each one after.</summary>
public sealed class DeleteWireTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_delete_with_a_vendors_record_sends_it_as_json_on_every_attempt()
    {
        await using var server = new RecordingServer(HttpStatusCode.ServiceUnavailable, HttpStatusCode.NoContent);

        var removed = await Running(server, vendor => vendor.UnhookAsync("h-1", Ct));

        Assert.True(removed.IsSuccess, removed.IsSuccess ? null : removed.Error.Message);
        var json = """{"hook_id":"h-1"}"""u8.ToArray();
        Assert.Equal(2, server.Received.Count);
        Assert.All(server.Received, r =>
        {
            Assert.Equal(("DELETE", "/v1/hooks"), (r.Method, r.Path));
            Assert.Equal("application/json; charset=utf-8", r.Headers["Content-Type"]);
            Assert.Equal(json.Length.ToString(System.Globalization.CultureInfo.InvariantCulture), r.Headers["Content-Length"]);
            Assert.Equal(json, r.Body);
        });
    }

    [Fact]
    public async Task A_delete_with_a_documents_bytes_sends_them_under_their_media_type_on_every_attempt()
    {
        await using var server = new RecordingServer(HttpStatusCode.ServiceUnavailable, HttpStatusCode.NoContent);
        var xml = "<unhook id=\"h-1\"/>"u8.ToArray();

        var removed = await Running(server, vendor => vendor.UnhookContentAsync(xml, Ct));

        Assert.True(removed.IsSuccess, removed.IsSuccess ? null : removed.Error.Message);
        Assert.Equal(2, server.Received.Count);
        Assert.All(server.Received, r =>
        {
            Assert.Equal(("DELETE", "/v1/hooks"), (r.Method, r.Path));
            Assert.Equal("application/xml", r.Headers["Content-Type"]);
            Assert.Equal(xml.Length.ToString(System.Globalization.CultureInfo.InvariantCulture), r.Headers["Content-Length"]);
            Assert.Equal(xml, r.Body);
        });
    }

    private static async Task<Result<Unit>> Running(RecordingServer server, Func<Vendor, Task<Result<Unit>>> send)
    {
        var services = new ServiceCollection().AddLogging();
        services.AddLeveeProvider<Vendor>(http => http.BaseAddress = server.Address, o => o.RetryDelay = TimeSpan.Zero);
        await using var provider = services.BuildServiceProvider();
        using (AmbientOperation.Enter(new OperationContext(new Member("ada", "acme"), LeveeComposition.Catalog.Find("probe.charge")!,
            new WorkScope("acme", ReadOnly: false), DateTimeOffset.UnixEpoch)))
        {
            return await send(provider.GetRequiredService<Vendor>());
        }
    }
}
