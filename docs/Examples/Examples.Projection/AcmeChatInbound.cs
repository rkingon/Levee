using Examples.Contracts;
using Levee;

namespace Examples.Projection;

/// <summary>A message Acme's chat pushed for a tenant's account: the note it's kept as, and what it says.</summary>
public sealed record AcmeChatMessage(Guid Note, string Text);

// begin-snippet: held-socket-hook
// Acme's chat messages, pushed over the socket Levee holds: no signature to verify, since the socket is Acme's own channel,
// authenticated with the account's key. Each is kept in the tenant's scope, as its connection, as a webhook's would be.
public sealed class AcmeChatInbound : IInboundHook<AcmeChatMessage>
{
    public async Task<Result<Unit>> DeliverAsync(AcmeChatMessage message, InboundDelivery delivery, InboundSender send, CancellationToken ct)
    {
        var kept = await send.WriteAsync("keep", new KeepAcmeEvent(message.Note, message.Text), ct);
        return kept.IsSuccess ? Unit.Value : kept.Error;
    }
}
// end-snippet
