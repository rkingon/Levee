using System.Net;
using System.Net.WebSockets;
using System.Text;
using System.Threading.Channels;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Levee.Testing;

/// <summary>
/// A vendor's push socket, faked on this machine's loopback: the app's adapter connects to <see cref="Url"/> as it would to the
/// vendor (its own <c>ClientWebSocket</c>, its own framing and acknowledgements), and the test plays the vendor on each
/// connection it opened (<see cref="ConnectedAsync"/>). Started alone (<see cref="StartAsync"/>), the Host's holders run as in
/// production; registered (<c>services.AddLeveeVendorSocket()</c>), they're held for the test to drive (<see cref="HoldAsync"/>).
/// </summary>
public sealed class VendorSocket : IAsyncDisposable
{
    private readonly WebApplication _server;
    private readonly Channel<VendorSocketConnection> _connections = Channel.CreateUnbounded<VendorSocketConnection>();
    private volatile bool _background;
    private IServiceProvider? _host;
    private int _disposed;

    private VendorSocket(WebApplication server, Uri url)
    {
        _server = server;
        Url = url;
    }

    /// <summary>Where the adapter connects, <c>ws://127.0.0.1:&lt;port&gt;/</c>: what the vendor's handshake would answer, or its gateway's address.</summary>
    public Uri Url { get; }

    /// <summary>Whether the Host's holders run on their own, as told during composition: held for the test to drive otherwise.</summary>
    internal bool Background => _background;

    /// <summary>A fake vendor socket listening on loopback, apart from any Host: the Host's own supervisor starts its holders.</summary>
    public static async Task<VendorSocket> StartAsync(CancellationToken ct)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseKestrel(o => o.Listen(IPAddress.Loopback, 0));
        var server = builder.Build();
        server.UseWebSockets();
        VendorSocket? socket = null;
        server.Run(async http =>
        {
            if (!http.WebSockets.IsWebSocketRequest || socket is null)
            {
                http.Response.StatusCode = StatusCodes.Status400BadRequest;
                return;
            }
            var opened = await http.WebSockets.AcceptWebSocketAsync();
            var connection = new VendorSocketConnection(opened, $"{http.Request.Path}{http.Request.QueryString}",
                http.Request.Headers.ToDictionary(h => h.Key, h => h.Value.ToString(), StringComparer.OrdinalIgnoreCase));
            await socket._connections.Writer.WriteAsync(connection, http.RequestAborted);
            await connection.RunAsync(http.RequestAborted);
        });
        await server.StartAsync(ct);
        var address = server.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
        socket = new VendorSocket(server, new UriBuilder(address) { Scheme = "ws" }.Uri);
        return socket;
    }

    /// <summary>
    /// The Host's holders run on their own after all, its supervisor starting one for each connection as in production, for a
    /// fixture of its own whose tests play the vendor on whatever connects. Told during composition, where the schedule is made.
    /// </summary>
    public VendorSocket HoldsInBackground()
    {
        _background = true;
        return this;
    }

    /// <summary>The next connection the adapter opens, or one it opened and the test hasn't taken yet, in the order they opened.</summary>
    public async Task<VendorSocketConnection> ConnectedAsync(CancellationToken ct) => await _connections.Reader.ReadAsync(ct);

    /// <summary>
    /// One holder's term on <paramref name="connection"/> of <paramref name="source"/>, now, in the Host the socket is registered
    /// in: its claim taken, the adapter run as production runs it (its credential handed, the vendor connected), each envelope
    /// it accepts kept and processed on the Host's worker. Ends as the term does or as <paramref name="ct"/> is cancelled, its
    /// claim released; so a test starts it, plays the vendor, then cancels it and awaits how it ended.
    /// </summary>
    public async Task<InboundHoldEnd> HoldAsync(string source, Guid connection, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(source);
        var host = _host ?? throw new InvalidOperationException(TestingChecks.SocketHoldUnstarted.Format(source));
        var driver = host.GetService<IInboundDriver>() ?? throw new InvalidOperationException(TestingChecks.InboundUncomposed.Format(source));
        var held = host.GetServices<InboundSource>().FirstOrDefault(s => s.Name == source && s.Options.Socket is not null)
            ?? throw new InvalidOperationException(TestingChecks.SocketHoldUnknown.Format(source,
                string.Join(", ", host.GetServices<InboundSource>().Where(s => s.Options.Socket is not null).Select(s => s.Name)) is { Length: > 0 } named ? named : "none"));
        return await driver.HoldAsync(held, connection, ct) switch
        {
            HoldEnd.Held => InboundHoldEnd.Held,
            HoldEnd.Superseded => InboundHoldEnd.Superseded,
            HoldEnd.Failed => InboundHoldEnd.Failed,
            _ => InboundHoldEnd.Ended,
        };
    }

    internal void Attach(IServiceProvider host) => _host = host;

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            _connections.Writer.TryComplete();
            await _server.DisposeAsync();
        }
    }
}

/// <summary>One connection the adapter opened to a <see cref="VendorSocket"/>: the test plays the vendor on it.</summary>
public sealed class VendorSocketConnection
{
    private readonly WebSocket _socket;
    private readonly IReadOnlyDictionary<string, string> _headers;
    private readonly Channel<string> _received = Channel.CreateUnbounded<string>();
    private readonly Lock _lock = new();

    // A frame at a time, as a socket takes them: each send waits on the one before it.
    private Task _sent = Task.CompletedTask;

    internal VendorSocketConnection(WebSocket socket, string path, IReadOnlyDictionary<string, string> headers)
    {
        _socket = socket;
        Path = path;
        _headers = headers;
    }

    /// <summary>The path and query the adapter connected to.</summary>
    public string Path { get; }

    /// <summary>A header the adapter's handshake sent (<c>Authorization</c>); null when it sent none.</summary>
    public string? Header(string name) => _headers.TryGetValue(name, out var value) ? value : null;

    /// <summary>Whether the adapter or the test has closed it.</summary>
    public bool Closed => _socket.State is not WebSocketState.Open;

    /// <summary>A text frame, as the vendor sends one: an envelope, a hello, a request to reconnect.</summary>
    public Task SendAsync(string text, CancellationToken ct) => SendAsync(Encoding.UTF8.GetBytes(text), WebSocketMessageType.Text, ct);

    /// <summary>A binary frame, as a vendor that compresses or encodes its frames sends one.</summary>
    public Task SendAsync(ReadOnlyMemory<byte> bytes, CancellationToken ct) => SendAsync(bytes, WebSocketMessageType.Binary, ct);

    /// <summary>
    /// The next frame the adapter sent (an acknowledgement, an identify, a heartbeat), as text; null once it closed. A frame it
    /// never sends (an envelope it didn't acknowledge) is a wait that ends with <paramref name="ct"/>.
    /// </summary>
    public async Task<string?> ReceiveAsync(CancellationToken ct) =>
        await _received.Reader.WaitToReadAsync(ct) && _received.Reader.TryRead(out var frame) ? frame : null;

    /// <summary>The vendor ends the connection, as it does to refresh one: the adapter connects again.</summary>
    public async Task CloseAsync(CancellationToken ct)
    {
        if (_socket.State == WebSocketState.Open)
        {
            await InTurn(() => _socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "the vendor ended it", ct));
        }
    }

    private Task SendAsync(ReadOnlyMemory<byte> bytes, WebSocketMessageType type, CancellationToken ct) =>
        InTurn(() => _socket.SendAsync(bytes, type, endOfMessage: true, ct).AsTask());

    private Task InTurn(Func<Task> send)
    {
        lock (_lock)
        {
            _sent = _sent.ContinueWith(_ => send(), CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default).Unwrap();
            return _sent;
        }
    }

    /// <summary>Reads what the adapter sends until either side closes, the server's request held open as long.</summary>
    internal async Task RunAsync(CancellationToken ct)
    {
        var buffer = new byte[16 * 1024];
        try
        {
            using var frame = new MemoryStream();
            while (_socket.State is WebSocketState.Open or WebSocketState.CloseSent)
            {
                var read = await _socket.ReceiveAsync(buffer.AsMemory(), ct);
                if (read.MessageType == WebSocketMessageType.Close)
                {
                    if (_socket.State == WebSocketState.CloseReceived)
                    {
                        await _socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, ct);
                    }
                    break;
                }
                frame.Write(buffer, 0, read.Count);
                if (read.EndOfMessage)
                {
                    await _received.Writer.WriteAsync(Encoding.UTF8.GetString(frame.GetBuffer(), 0, (int)frame.Length), ct);
                    frame.SetLength(0);
                }
            }
        }
        catch (Exception e) when (e is WebSocketException or OperationCanceledException)
        {
        }
        finally
        {
            _received.Writer.TryComplete();
        }
    }
}

/// <summary>How a hold a test drove ended.</summary>
public enum InboundHoldEnd
{
    /// <summary>Its term ended, or the test cancelled it: its claim released, and what it kept is processed on the Host's worker.</summary>
    Ended,

    /// <summary>Not taken: another holder holds the connection, or its root is gone or left out by <c>where</c>.</summary>
    Held,

    /// <summary>Another holder took over, or its connection changed while it held it.</summary>
    Superseded,

    /// <summary>The adapter answered a failure or threw.</summary>
    Failed,
}

public static class VendorSocketServiceCollectionExtensions
{
    /// <summary>
    /// A fake vendor socket for this Host's held sources, listening on loopback, returned to play the vendor on: the Host's holders
    /// are held for the test to drive (<see cref="VendorSocket.HoldAsync"/>) unless told otherwise (<see cref="VendorSocket.HoldsInBackground"/>),
    /// so one never takes answers another test queued.
    /// </summary>
    public static VendorSocket AddLeveeVendorSocket(this IServiceCollection services) =>
        services.AddLeveeVendorSocket(VendorSocket.StartAsync(CancellationToken.None).GetAwaiter().GetResult());

    /// <summary>
    /// <paramref name="socket"/>, started before the Host was built so its <see cref="VendorSocket.Url"/> could be set as the
    /// adapter's setting, registered as <see cref="AddLeveeVendorSocket(IServiceCollection)"/> registers one.
    /// </summary>
    public static VendorSocket AddLeveeVendorSocket(this IServiceCollection services, VendorSocket socket)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(socket);
        services.AddSingleton(socket);
        services.AddSingleton(new InboundSocketsHeld(() => socket.Background));
        services.AddSingleton<Microsoft.Extensions.Hosting.IHostedService>(s => new SocketAttached(socket, s));
        return socket;
    }
}

/// <summary>The fake told the Host it's registered in as the Host starts, so a test's hold runs there; stopped with it.</summary>
internal sealed class SocketAttached(VendorSocket socket, IServiceProvider host) : Microsoft.Extensions.Hosting.IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        socket.Attach(host);
        return Task.CompletedTask;
    }

    public async Task StopAsync(CancellationToken cancellationToken) => await socket.DisposeAsync();
}
