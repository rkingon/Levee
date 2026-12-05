using Examples.Contracts;
using Levee;

namespace Examples.Projection;

/// <summary>An event Acme sends for a tenant's account: the note it's kept as, and what it says.</summary>
public sealed record AcmeEvent(Guid Note, string Message);

// begin-snippet: inbound-scope-source
// Acme's events for a tenant's account, a Standard Webhooks vendor: kept in the tenant's scope, as its connection.
public sealed class AcmeEventsInbound : IInboundSource<AcmeEvent>
{
    public string? EventId(InboundEnvelope envelope) => InboundSignatures.StandardWebhooksId(envelope);

    public bool Verify(InboundEnvelope envelope, InboundMaterial material, DateTimeOffset now) => InboundSignatures.StandardWebhooks(envelope, material, now);

    public async Task<Result<Unit>> DeliverAsync(AcmeEvent acme, InboundDelivery delivery, InboundSender send, CancellationToken ct)
    {
        var kept = await send.WriteAsync("keep", new KeepAcmeEvent(acme.Note, acme.Message), ct);
        return kept.IsSuccess ? Unit.Value : kept.Error;
    }
}
// end-snippet
