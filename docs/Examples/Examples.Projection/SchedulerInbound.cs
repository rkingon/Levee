using Examples.Contracts;
using Levee;

namespace Examples.Projection;

/// <summary>A tick from the platform's scheduling vendor: which run, and the day it's for.</summary>
public sealed record SchedulerTick(string Job, DateOnly Day);

// begin-snippet: inbound-platform-source
// The platform's own scheduler account, a Standard Webhooks vendor: its tick starts the nightly digests, as the system.
public sealed class SchedulerInbound : IInboundSource<SchedulerTick>
{
    public string? EventId(InboundEnvelope envelope) => InboundSignatures.StandardWebhooksId(envelope);

    public bool Verify(InboundEnvelope envelope, InboundMaterial material, DateTimeOffset now) => InboundSignatures.StandardWebhooks(envelope, material, now);

    // StartNightlyDigests is Platform: what a delivery bound to the platform may send. A tenant's operation is refused.
    public async Task<Result<Unit>> DeliverAsync(SchedulerTick tick, InboundDelivery delivery, InboundSender send, CancellationToken ct)
    {
        if (tick.Job != "nightly-digests")
        {
            return Unit.Value;
        }
        var started = await send.WriteAsync("start", new StartNightlyDigests(tick.Day), ct);
        return started.IsSuccess ? Unit.Value : started.Error;
    }
}
// end-snippet
