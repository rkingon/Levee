using Examples.Contracts;
using Levee;

namespace Examples.Projection;

/// <summary>A payment Acme makes for a tenant's account, in its live mode or its test mode.</summary>
public sealed record AcmePayment(Guid Id, decimal Amount, bool Live);

// begin-snippet: inbound-partition-source
// Acme's payments for a tenant whose live and test modes share one connection, its root isolated by the tenant: each kept in
// the mode Acme made it in, named from the event, so every attempt names the same one. Levee holds it to the tenant.
public sealed class AcmePaymentsInbound : IInboundSource<AcmePayment>
{
    public string? EventId(InboundEnvelope envelope) => InboundSignatures.StandardWebhooksId(envelope);

    public bool Verify(InboundEnvelope envelope, InboundMaterial material, DateTimeOffset now) => InboundSignatures.StandardWebhooks(envelope, material, now);

    public async Task<Result<Unit>> DeliverAsync(AcmePayment payment, InboundDelivery delivery, InboundSender send, CancellationToken ct)
    {
        // Null only for a delivery kept before its root bound the tenant whole: held, as it was accepted, to the tenant's own key.
        if (delivery.Partition is not { } tenant)
        {
            return Error.Forbidden("acme.unbound", "The payment was accepted for the tenant's own key, not one of its modes.");
        }
        var kept = await send.WriteAsync("keep", new KeepAcmePayment(WorkScope.Partitioned(tenant, payment.Live ? "live" : "test"), payment.Id, payment.Amount), ct);
        return kept.IsSuccess ? Unit.Value : kept.Error;
    }
}
// end-snippet
