using Examples.Contracts;
using Levee;

namespace Examples.Projection;

/// <summary>A text sent to the platform's short code: who sent it, the keyword it starts with, and what it says.</summary>
public sealed record ShortCodeText(string Phone, string Keyword, string Body);

// begin-snippet: inbound-handoff-source
// The platform's short code, a vendor account no project holds: each text routed to the project its keyword names, then handed
// there, so its writes land in that project and nowhere else. The route is decided once, so a retry hands it to the same one.
public sealed class ShortCodeInbound : IInboundSource<ShortCodeText>
{
    public string? EventId(InboundEnvelope envelope) => InboundSignatures.StandardWebhooksId(envelope);

    public bool Verify(InboundEnvelope envelope, InboundMaterial material, DateTimeOffset now) => InboundSignatures.StandardWebhooks(envelope, material, now);

    public async Task<Result<Unit>> DeliverAsync(ShortCodeText text, InboundDelivery delivery, InboundSender send, CancellationToken ct)
    {
        var route = await send.DecideAsync("route", new RouteShortCodeText(text.Keyword), r => r.Project is not null, ct);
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
            new ReceiveShortCodeText(WorkScope.Partitioned(project, "live"), delivery.Connection, delivery.EventId, text.Phone, text.Body), ct);
        return received.IsSuccess ? Unit.Value : received.Error;
    }
}
// end-snippet
