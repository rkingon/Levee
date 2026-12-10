using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Levee.Generated;
using Levee.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Levee.Tests;

/// <summary>
/// A vendor whose server closes a reused connection after reading a request and before answering it: .NET's own handler
/// sends it again on a new connection, beneath every handler Levee counts. Each request it receives is kept with the send id
/// it carried.
/// </summary>
internal sealed class ClosingServer : IAsyncDisposable
{
    private const string Answer = """{"part_number":"p","price":2}""";

    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _accepting;
    private int _connections;

    public ClosingServer()
    {
        _listener.Start();
        _accepting = AcceptAsync();
    }

    public Uri Address => new($"http://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}/v1/");

    public ConcurrentQueue<(int Connection, string Path, string? SendId)> Received { get; } = new();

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
            for (var request = 1; ; request++)
            {
                var head = await ReadHeadAsync(stream);
                if (head is null)
                {
                    return;
                }
                var lines = head.Split("\r\n");
                var sendId = lines.Skip(1).Select(l => l.Split(':', 2)).Where(p => p.Length == 2 && p[0].Equals("X-Request-Id", StringComparison.OrdinalIgnoreCase))
                    .Select(p => p[1].Trim()).FirstOrDefault();
                Received.Enqueue((connection, lines[0].Split(' ')[1], sendId));
                // The first connection's second request: read whole, then the connection closed with nothing answered.
                if (connection == 1 && request == 2)
                {
                    client.Client.Close();
                    return;
                }
                var body = Encoding.UTF8.GetBytes(Answer);
                var response = Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: {body.Length}\r\nConnection: keep-alive\r\n\r\n");
                await stream.WriteAsync(response);
                await stream.WriteAsync(body);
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
        _stop.Dispose();
    }
}

/// <summary>The guarantee: one recorded call per attempt, its send id on every physical request the transport makes of it.</summary>
public sealed class TransportResendTests
{
    [Fact]
    public async Task A_billed_send_the_transport_resends_is_one_record_and_carries_its_send_id_both_times()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = new ClosingServer();
        using var transport = new Transport();
        var ledger = new Ledger(transport);
        var services = new ServiceCollection().AddLogging();
        services.AddSingleton<IBilledSendLedger>(ledger);
        services.AddLeveeProvider<Vendor>(http => http.BaseAddress = server.Address, o => o.RetryDelay = TimeSpan.Zero);
        await using var provider = services.BuildServiceProvider();
        var vendor = provider.GetRequiredService<Vendor>();

        // A first request leaves the connection pooled, so the next goes out on a reused one.
        Assert.True((await vendor.LookupAsync("warm", ct)).IsSuccess);
        Result<Quote> quote;
        using (AmbientOperation.Enter(new OperationContext(new Member("ada", "acme"), LeveeComposition.Catalog.Find("probe.charge")!,
            new WorkScope("acme", ReadOnly: false), DateTimeOffset.UnixEpoch)))
        {
            quote = await vendor.QuoteAsync("p", ct);
        }

        Assert.True(quote.IsSuccess, quote.IsSuccess ? null : quote.Error.Message);
        var (send, _, _, _) = Assert.Single(ledger.Started);
        var quotes = server.Received.Where(r => r.Path.StartsWith("/v1/quotes/", StringComparison.Ordinal)).ToList();
        Assert.Equal([(1, send.Id.ToString()), (2, send.Id.ToString())], quotes.Select(r => (r.Connection, r.SendId)));
        Assert.Equal(new BilledSendEnd(BilledOutcome.Answered, 200, null, MayHaveReached: true, Attempts: 1), Assert.Single(ledger.Ended).End);
    }

    /// <summary>
    /// .NET's own handler, the transport the factory makes, traces and reports a request by its address whole where it's
    /// listened to: a key in the path would be there. The provider's handler writes none of it.
    /// </summary>
    [Fact]
    public async Task A_key_in_the_path_reaches_the_vendor_and_no_span_or_diagnostic_event_of_dotnets_own()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = new ClosingServer();
        var told = new ConcurrentQueue<string>();
        // Every listener here is the process's: each keeps only what's told in this test's own trace, as tests run at once.
        using var root = new System.Diagnostics.Activity("test").SetIdFormat(System.Diagnostics.ActivityIdFormat.W3C).Start();
        var trace = root.TraceId;
        using var spans = new System.Diagnostics.ActivityListener
        {
            ShouldListenTo = _ => true,
            Sample = (ref System.Diagnostics.ActivityCreationOptions<System.Diagnostics.ActivityContext> _) => System.Diagnostics.ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = a =>
            {
                if (a.TraceId == trace)
                {
                    told.Enqueue($"{a.DisplayName} {string.Join(" ", a.TagObjects.Select(t => $"{t.Value}"))}");
                }
            },
        };
        System.Diagnostics.ActivitySource.AddActivityListener(spans);
        using var events = System.Diagnostics.DiagnosticListener.AllListeners.Subscribe(new Heard(told, trace));
        using var http = new HttpEvents(told, trace);
        var services = new ServiceCollection().AddLogging();
        services.AddLeveeProvider<Vendor>(http => http.BaseAddress = server.Address, o => o.RetryDelay = TimeSpan.Zero);
        await using var provider = services.BuildServiceProvider();
        var vendor = provider.GetRequiredService<Vendor>();

        var quote = await vendor.PathedAsync("{credential}/info.json", ProviderCredential.Path("conn-zip", "key-mark"), ct);

        Assert.True(quote.IsSuccess, quote.IsSuccess ? null : quote.Error.Message);
        Assert.Equal("/v1/key-mark/info.json", Assert.Single(server.Received).Path);
        Assert.Contains(told, t => t.StartsWith("RequestStart", StringComparison.Ordinal) && t.Contains("%7Bcredential%7D", StringComparison.Ordinal));
        Assert.All(told, t => Assert.DoesNotContain("key-mark", t, StringComparison.Ordinal));
    }

    /// <summary>
    /// .NET's <c>System.Net.Http</c> events, every level, written in <paramref name="trace"/>: the client's request start logs its
    /// path whole, on the request's own flow.
    /// </summary>
    private sealed class HttpEvents(ConcurrentQueue<string> told, System.Diagnostics.ActivityTraceId trace) : System.Diagnostics.Tracing.EventListener
    {
        protected override void OnEventSourceCreated(System.Diagnostics.Tracing.EventSource eventSource)
        {
            if (eventSource.Name == "System.Net.Http")
            {
                EnableEvents(eventSource, System.Diagnostics.Tracing.EventLevel.LogAlways, System.Diagnostics.Tracing.EventKeywords.All);
            }
        }

        protected override void OnEventWritten(System.Diagnostics.Tracing.EventWrittenEventArgs eventData)
        {
            if (System.Diagnostics.Activity.Current?.TraceId == trace)
            {
                told.Enqueue($"{eventData.EventName} {string.Join(" ", eventData.Payload ?? [])}");
            }
        }
    }

    private sealed class Heard(ConcurrentQueue<string> told, System.Diagnostics.ActivityTraceId trace)
        : IObserver<System.Diagnostics.DiagnosticListener>, IObserver<KeyValuePair<string, object?>>
    {
        public void OnNext(System.Diagnostics.DiagnosticListener value) => value.Subscribe(this);

        public void OnNext(KeyValuePair<string, object?> value)
        {
            if (System.Diagnostics.Activity.Current?.TraceId == trace)
            {
                told.Enqueue($"{value.Key} {value.Value}");
            }
        }

        public void OnCompleted()
        {
        }

        public void OnError(Exception error)
        {
        }
    }
}
