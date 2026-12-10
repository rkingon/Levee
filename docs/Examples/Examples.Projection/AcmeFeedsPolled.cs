using Examples.Contracts;
using Levee;

namespace Examples.Projection;

// begin-snippet: inbound-poll
// Acme's events for a tenant's account, read since the cursor as its connection: each named by the id its webhook's delivery of
// it carries, so an event both bring is one delivery.
public sealed class AcmeEventsPoll : IInboundPoll<AcmeEvent>
{
    public async Task<Result<InboundPage<AcmeEvent>>> PollAsync(InboundPoll poll, CancellationToken ct) =>
        (await poll.ReadAsync(new ReadAcmeFeed("events", poll.Cursor), ct))
            .Map(page => new InboundPage<AcmeEvent>([.. page.Items.Select(i => new InboundPolled<AcmeEvent>(i.Id, new AcmeEvent(i.Note, i.Message)))], page.Next));
}
// end-snippet

// begin-snippet: inbound-poll-only
// Acme's statements, which no webhook sends: polled from each tenant's connection, then kept as a note as the connection.
public sealed class AcmeStatementsInbound : IInboundHook<AcmeEvent>, IInboundPoll<AcmeEvent>
{
    public async Task<Result<InboundPage<AcmeEvent>>> PollAsync(InboundPoll poll, CancellationToken ct) =>
        (await poll.ReadAsync(new ReadAcmeFeed("statements", poll.Cursor), ct))
            .Map(page => new InboundPage<AcmeEvent>([.. page.Items.Select(i => new InboundPolled<AcmeEvent>(i.Id, new AcmeEvent(i.Note, i.Message)))], page.Next));

    public async Task<Result<Unit>> DeliverAsync(AcmeEvent statement, InboundDelivery delivery, InboundSender send, CancellationToken ct)
    {
        var kept = await send.WriteAsync("keep", new KeepAcmeEvent(statement.Note, statement.Message), ct);
        return kept.IsSuccess ? Unit.Value : kept.Error;
    }
}
// end-snippet

// begin-snippet: inbound-children-poll
// One mailbox of a tenant's Acme account, read since its own cursor as the connection. Acme numbers each mailbox's events from
// 1, so each is named by its mailbox and its number, each escaped: two mailboxes' 42 are two events, as their webhook names them.
public sealed class AcmeMailboxPoll : IInboundPoll<AcmeEvent>
{
    public async Task<Result<InboundPage<AcmeEvent>>> PollAsync(InboundPoll poll, CancellationToken ct) =>
        (await poll.ReadAsync(new ReadAcmeFeed($"mailboxes/{poll.Child}", poll.Cursor), ct))
            .Map(page => new InboundPage<AcmeEvent>([.. page.Items.Select(i => new InboundPolled<AcmeEvent>(
                $"{Uri.EscapeDataString(poll.Child!)}/{Uri.EscapeDataString(i.Id)}", new AcmeEvent(i.Note, i.Message)))], page.Next));
}
// end-snippet

/// <summary>A sent message's status as Acme reports it, numbered by Acme in the order the carrier made its changes.</summary>
public sealed record AcmeStatus(string Message, long Sequence, string Status);

// begin-snippet: inbound-status-source
// Each sent message's status, read from Acme's changes to it since the last one seen, as the connection: an event per change,
// named by the message and Acme's number for it, so a change read twice is one delivery, and the last its cursor. The hook's
// write is the change's, held to the tenant's scope and kept once per step; a page's changes are delivered at once, and the
// one whose write loses the race to the message is retried, reading what won.
public sealed class AcmeStatusesInbound : IInboundHook<AcmeStatus>, IInboundPoll<AcmeStatus>
{
    public async Task<Result<InboundPage<AcmeStatus>>> PollAsync(InboundPoll poll, CancellationToken ct) =>
        (await poll.ReadAsync(new ReadAcmeStatuses(poll.Child!, poll.Cursor), ct))
            .Map(read => new InboundPage<AcmeStatus>([.. read.Changes.Select(change => new InboundPolled<AcmeStatus>(
                $"{Uri.EscapeDataString(poll.Child!)}/{change.Sequence}", new AcmeStatus(poll.Child!, change.Sequence, change.Status)))],
                read.Changes is [.., var last] ? $"{last.Sequence}" : poll.Cursor));

    public async Task<Result<Unit>> DeliverAsync(AcmeStatus status, InboundDelivery delivery, InboundSender send, CancellationToken ct)
    {
        var tracked = await send.WriteAsync("status", new TrackAcmeMessage(status.Message, status.Sequence, status.Status), ct);
        return tracked.IsSuccess ? Unit.Value : tracked.Error;
    }
}
// end-snippet
