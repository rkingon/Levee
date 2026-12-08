using System.Text.Json;
using Examples.Contracts;
using Levee;

namespace Examples.Projection;

/// <summary>A message Telnyx posts to the platform's number: its event, the text its payload is.</summary>
public sealed record TelnyxMessage(TelnyxEvent Data);

public sealed record TelnyxEvent(string Id, string EventType, TelnyxText Payload);

public sealed record TelnyxText(TelnyxNumber From, string Text);

public sealed record TelnyxNumber(string PhoneNumber);

// begin-snippet: inbound-ed25519-source
// The platform's number on Telnyx, which signs "{timestamp}|{body}" with Ed25519: verified with the account's public keys, either
// while one rotates, and named by the event id the signed body carries. Its texts are routed as the short code's are.
public sealed class TelnyxInbound : IInboundSource<TelnyxMessage>
{
    public string? EventId(InboundEnvelope envelope)
    {
        try
        {
            using var body = JsonDocument.Parse(envelope.Body);
            return body.RootElement.TryGetProperty("data", out var data) && data.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.String
                ? id.GetString()
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public bool Verify(InboundEnvelope envelope, InboundMaterial material, DateTimeOffset now) =>
        InboundSignatures.Ed25519(envelope, material, now, "telnyx-signature-ed25519", InboundSignatureText.Base64, "telnyx-timestamp", separator: "|");

    public async Task<Result<Unit>> DeliverAsync(TelnyxMessage message, InboundDelivery delivery, InboundSender send, CancellationToken ct)
    {
        // Telnyx posts an outbound text's status to the same webhook, in the same shape: only a received one is a text to route.
        if (message.Data.EventType != "message.received")
        {
            return Unit.Value;
        }
        var text = message.Data.Payload;
        var route = await send.DecideAsync("route", new RouteShortCodeText(text.Text.Split(' ', 2)[0]), r => r.Project is not null, ct);
        if (!route.IsSuccess)
        {
            return route.Error;
        }
        var project = route.Value.Project!;
        var handed = await send.HandToAsync(project, ct);
        if (!handed.IsSuccess)
        {
            return handed.Error;
        }
        var received = await send.WriteAsync("receive",
            new ReceiveShortCodeText(WorkScope.Partitioned(project, "live"), delivery.Connection, delivery.EventId, text.From.PhoneNumber, text.Text), ct);
        return received.IsSuccess ? Unit.Value : received.Error;
    }
}
// end-snippet
