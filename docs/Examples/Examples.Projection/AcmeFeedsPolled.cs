using Examples.Contracts;
using Levee;

namespace Examples.Projection;

// begin-snippet: inbound-poll
// Acme's events for a tenant's account, read since the cursor as its connection: each named by the id its webhook's delivery of
// it carries, so an event both bring is one delivery.
public sealed class AcmeEventsPoll : IInboundPoll<AcmeEvent>
{
    public async Task<Result<InboundPage<AcmeEvent>>> PollAsync(InboundPoll poll, CancellationToken ct) =>
        (await poll.ReadAsync(new ReadAcmeFeed(poll.Connection, "events", poll.Cursor), ct))
            .Map(page => new InboundPage<AcmeEvent>([.. page.Items.Select(i => new InboundPolled<AcmeEvent>(i.Id, new AcmeEvent(i.Note, i.Message)))], page.Next));
}
// end-snippet

// begin-snippet: inbound-poll-only
// Acme's statements, which no webhook sends: polled from each tenant's connection, then kept as a note as the connection.
public sealed class AcmeStatementsInbound : IInboundHook<AcmeEvent>, IInboundPoll<AcmeEvent>
{
    public async Task<Result<InboundPage<AcmeEvent>>> PollAsync(InboundPoll poll, CancellationToken ct) =>
        (await poll.ReadAsync(new ReadAcmeFeed(poll.Connection, "statements", poll.Cursor), ct))
            .Map(page => new InboundPage<AcmeEvent>([.. page.Items.Select(i => new InboundPolled<AcmeEvent>(i.Id, new AcmeEvent(i.Note, i.Message)))], page.Next));

    public async Task<Result<Unit>> DeliverAsync(AcmeEvent statement, InboundDelivery delivery, InboundSender send, CancellationToken ct)
    {
        var kept = await send.WriteAsync("keep", new KeepAcmeEvent(statement.Note, statement.Message), ct);
        return kept.IsSuccess ? Unit.Value : kept.Error;
    }
}
// end-snippet
