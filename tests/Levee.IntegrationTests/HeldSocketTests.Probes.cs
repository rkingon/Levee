using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;

namespace Levee.IntegrationTests;

/// <summary>A project line's socket: the app's own port over Levee's, marked to run long.</summary>
[Port(RunsLong = true)]
public interface IProjectSocket : IInboundSocket;

/// <summary>Which node a holder's adapter runs on.</summary>
public sealed record SocketNode(string Name);

/// <summary>What a test's vendor does for a line, and what the line's adapters did.</summary>
public sealed class SocketVendor
{
    private static readonly ConcurrentDictionary<Guid, SocketVendor> Lines = new();

    private readonly ConcurrentQueue<string> _nodes = new();

    private SocketVendor(Uri url) => Url = url;

    public Uri Url { get; }

    /// <summary>Held before the adapter asks for its credential, until the test lets it go on.</summary>
    public TaskCompletionSource? Gate { get; init; }

    /// <summary>Told as an adapter reaches its gate, before it asks for its credential.</summary>
    public TaskCompletionSource AtGate { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Another line whose credential the adapter asks for instead of its own.</summary>
    public Guid? OpensInstead { get; init; }

    /// <summary>Whether the acknowledgement fails, as a socket that broke after the envelope was read.</summary>
    public bool AckFails { get; set; }

    /// <summary>Whether the adapter goes on to the next envelope when one it frames is refused, as one catching its own framing error would.</summary>
    public bool GoesOn { get; set; }

    /// <summary>
    /// Where the adapter makes a billed read of its own before its handover: held there until the test lets it go on, then the
    /// read made and the hold ended.
    /// </summary>
    public TaskCompletionSource? BillGate { get; init; }

    /// <summary>Told as an adapter reaches its billed read's gate.</summary>
    public TaskCompletionSource AtBill { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>What the billed read answered, or what it threw: told once it's made.</summary>
    public TaskCompletionSource<(decimal? Value, Exception? Thrown)> Billed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Times the adapter was handed the credential.</summary>
    public int Uses => _uses;

    private int _uses;

    /// <summary>The credential an adapter kept past its call (a test's adapter only: LEVEE153 refuses an app's).</summary>
    public HandedCredential<HookKey>? Kept { get; set; }

    /// <summary>What reading the kept credential did after its call ended.</summary>
    public string? Late { get; set; }

    public IReadOnlyList<string> Nodes => [.. _nodes];

    public static SocketVendor For(Guid line, Uri url, Func<Uri, SocketVendor>? make = null) => Lines[line] = make?.Invoke(url) ?? new SocketVendor(url);

    public static SocketVendor With(Uri url, TaskCompletionSource? gate = null, Guid? opensInstead = null, TaskCompletionSource? billGate = null) =>
        new(url) { Gate = gate, OpensInstead = opensInstead, BillGate = billGate };

    public static SocketVendor Of(Guid line) => Lines[line];

    public void Holding(string node) => _nodes.Enqueue(node);

    public void Used(HandedCredential<HookKey> credential)
    {
        Interlocked.Increment(ref _uses);
        Kept = credential;
    }
}

/// <summary>
/// The vendor's socket for a project's line, as an app writes one: its credential opened in its own call, the socket connected
/// with it, each frame's envelope accepted before it's acknowledged, and a socket the vendor ends connected again.
/// </summary>
[Adapter(TakesCredentials = true)]
internal sealed class ProjectSocket(ICredentialHandover handover, SocketNode node, MeterApi meter) : IProjectSocket
{
    public async Task<Result<Unit>> HoldAsync(InboundSocket socket, CancellationToken ct)
    {
        var vendor = SocketVendor.Of(socket.Connection);
        vendor.Holding(node.Name);
        if (vendor.BillGate is { } billing)
        {
            vendor.AtBill.TrySetResult();
            await billing.Task.WaitAsync(ct);
            try
            {
                var read = await meter.ReadAsync($"socket-{socket.Connection:N}", ct);
                vendor.Billed.TrySetResult((read.IsSuccess ? read.Value.Value : null, null));
            }
            catch (Exception e)
            {
                vendor.Billed.TrySetResult((null, e));
                throw;
            }
            return Unit.Value;
        }
        if (vendor.Gate is { } gate)
        {
            vendor.AtGate.TrySetResult();
            await gate.Task.WaitAsync(ct);
        }
        try
        {
            return await handover.OpenAsync<ProjectLine, HookKey, Unit>(this, vendor.OpensInstead ?? socket.Connection, l => l.KeyA, [k => k.Secret],
                async (key, t) =>
                {
                    vendor.Used(key);
                    while (!t.IsCancellationRequested)
                    {
                        using var ws = new ClientWebSocket();
                        ws.Options.SetRequestHeader("Authorization", $"Bearer {key.Of(k => k.Secret)}");
                        await ws.ConnectAsync(vendor.Url, t);
                        var buffer = new byte[64 * 1024];
                        using var frame = new MemoryStream();
                        while (ws.State == WebSocketState.Open)
                        {
                            var read = await ws.ReceiveAsync(buffer.AsMemory(), t);
                            if (read.MessageType == WebSocketMessageType.Close)
                            {
                                break;
                            }
                            frame.Write(buffer, 0, read.Count);
                            if (!read.EndOfMessage)
                            {
                                continue;
                            }
                            using var envelope = JsonDocument.Parse(frame.ToArray());
                            frame.SetLength(0);
                            var id = envelope.RootElement.GetProperty("id").GetString()!;
                            var cursor = envelope.RootElement.TryGetProperty("cursor", out var at) ? at.GetString() : null;
                            var body = Encoding.UTF8.GetBytes(envelope.RootElement.GetProperty("body").GetRawText());
                            bool accepted;
                            try
                            {
                                accepted = await socket.AcceptAsync(id, body, cursor, a => vendor.AckFails
                                    ? throw new WebSocketException("The socket broke before the acknowledgement.")
                                    : ws.SendAsync(Encoding.UTF8.GetBytes($$"""{"ack":"{{id}}"}"""), WebSocketMessageType.Text, true, a), t);
                            }
                            catch (ArgumentException) when (vendor.GoesOn)
                            {
                                continue;
                            }
                            if (!accepted && !vendor.GoesOn)
                            {
                                return Unit.Value;
                            }
                        }
                    }
                    return Unit.Value;
                }, ct);
        }
        finally
        {
            if (vendor.Kept is { } kept)
            {
                try
                {
                    vendor.Late = kept.Of(k => k.Secret);
                }
                catch (InvalidOperationException e)
                {
                    vendor.Late = e.Message;
                }
            }
        }
    }
}

/// <summary>A held line's envelopes, each written in the project its body names, as the line's connection.</summary>
internal sealed class SocketHooks : IInboundHook<HookBody>
{
    public async Task<Result<Unit>> DeliverAsync(HookBody record, InboundDelivery delivery, InboundSender send, CancellationToken ct)
    {
        var written = await send.WriteAsync("record", new RecordHook(record.Project!, "sockets", delivery.EventId, record.Text), ct);
        return written.IsSuccess ? Unit.Value : written.Error;
    }
}
