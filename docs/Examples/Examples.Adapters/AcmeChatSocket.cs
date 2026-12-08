using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Examples.Application;
using Examples.Domain;
using Levee;

namespace Examples.Adapters;

/// <summary>Where Acme's chat gateway is.</summary>
[Settings("AcmeChat")]
internal sealed record AcmeChatSettings(Uri Gateway);

// begin-snippet: held-socket-adapter
// The tenant's account opened in this adapter's own call, the socket connected with it and held there: each envelope kept by
// its event's id, then acknowledged by its envelope's, and a socket Acme ends (to refresh it) connected again, until the term ends.
[Adapter(TakesCredentials = true)]
internal sealed class AcmeChatSocket(ICredentialHandover handover, AcmeChatSettings settings) : IAcmeChatSocket
{
    public Task<Result<Unit>> HoldAsync(InboundSocket socket, CancellationToken ct) =>
        handover.OpenAsync<TenantConnection, AcmeAccount, Unit>(this, socket.Connection, c => c.Account, [a => a.Key], async (account, t) =>
        {
            while (!t.IsCancellationRequested)
            {
                using var ws = new ClientWebSocket();
                ws.Options.SetRequestHeader("Authorization", $"Bearer {account.Of(a => a.Key)}");
                await ws.ConnectAsync(settings.Gateway, t);
                // Acme caps a message at 256 KiB; one may come in several frames, so it's read whole before it's framed.
                var frame = new byte[256 * 1024];
                while (true)
                {
                    var (length, read) = (0, default(ValueWebSocketReceiveResult));
                    do
                    {
                        read = await ws.ReceiveAsync(frame.AsMemory(length), t);
                        length += read.Count;
                    }
                    while (!read.EndOfMessage && length < frame.Length);
                    if (read is not { MessageType: WebSocketMessageType.Text, EndOfMessage: true })
                    {
                        break;
                    }
                    using var envelope = JsonDocument.Parse(frame.AsMemory(0, length));
                    var id = envelope.RootElement.GetProperty("envelope_id").GetString()!;
                    var body = Encoding.UTF8.GetBytes(envelope.RootElement.GetProperty("payload").GetRawText());
                    var acknowledged = await socket.AcceptAsync(envelope.RootElement.GetProperty("event_id").GetString()!, body, cursor: null,
                        a => ws.SendAsync(JsonSerializer.SerializeToUtf8Bytes(new Dictionary<string, string> { ["envelope_id"] = id }), WebSocketMessageType.Text, true, a), t);
                    if (!acknowledged)
                    {
                        return Unit.Value;
                    }
                }
            }
            return Unit.Value;
        }, ct);
}
// end-snippet
