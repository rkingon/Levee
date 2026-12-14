using Levee;

namespace Examples.Contracts;

// begin-snippet: connection-intake-contract
// The tenant's key, taken in once: written, never answered back, kept out of the audit, and sealed where it's kept.
[Operation("acme.connect", "member", Summary = "Connects the tenant's own Acme account, or takes the new key Acme issued it.",
    Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record ConnectAcme(Guid Connection, string Tenant, string Account, [property: Secret] string Key) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}
// end-snippet

// begin-snippet: connection-first-send
// The first send with a key just taken in: a job, run once the connection has committed, as the tenant's member who connected it.
[Operation("acme.check", "member", Summary = "Checks the tenant's Acme account answers with its key.", Internal = true,
    Errors = ["acme.unknown_connection"])]
public sealed record CheckAcmeConnection(Guid Connection, string Tenant) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}
// end-snippet

// The secret Acme signs the account's webhooks with, issued apart from its key: taken in once, sealed in the slot a rotation writes.
// Sent again, it rotates again and ends the old key's overlap early, so it's never a job, and a client retries it with a key.
[Operation("acme.webhook_key", "member", Summary = "Takes the secret Acme signs the tenant's account's webhooks with.",
    Effects = Effects.Write, Idempotency = Idempotency.None, Errors = ["acme.unknown_connection"])]
public sealed record RotateAcmeWebhookKey(Guid Connection, string Tenant, [property: Secret] string Secret) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

[Operation("acme.rate", "member", Summary = "The shipping rate to an area, from the tenant's own Acme account.", Errors = ["acme.unknown_connection"])]
public sealed record FindAccountRate(Guid Connection, string Tenant, string Zip3) : IOperation<decimal>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

[Operation("acme.ledger_balance", "member", Summary = "A balance at Acme's ledger, through the tenant's own client there.", Errors = ["acme.unknown_connection"])]
public sealed record FindTenantBalance(Guid Connection, string Tenant, string Account) : IOperation<decimal>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

// begin-snippet: connection-event-contract
// An event Acme sent for the tenant's account, kept as a note: run in its caller's scope, the tenant's connection the delivery
// came for, never a scope the vendor's payload names.
[Operation("acme.event", "acme-events", Summary = "Keeps an event Acme sent for the tenant's account.", Internal = true, CallerScoped = true,
    Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record KeepAcmeEvent(Guid Note, string Message) : IOperation<Unit>;
// end-snippet

// begin-snippet: inbound-status-contract
// A sent message's status, as Acme reports it and numbered by Acme: written by the status hook in its caller's scope, to a
// message of its caller's own connection, which no input names.
[Operation("acme.message_status", "acme-events", Summary = "Tracks a sent message's status as Acme reports it.", Internal = true, CallerScoped = true,
    Effects = Effects.Write, Idempotency = Idempotency.Idempotent, Errors = ["acme.unknown_message"])]
public sealed record TrackAcmeMessage(string AcmeId, long Sequence, string Status) : IOperation<Unit>;

// A sent message's statuses at Acme since the one last seen, oldest first: the read its status poll sends as the connection,
// of the caller's own account.
[Operation("acme.message_statuses", "acme-events", Summary = "A sent message's statuses at Acme since the one last seen.", Internal = true, CallerScoped = true,
    Errors = ["acme.unknown_connection"])]
public sealed record ReadAcmeStatuses(string AcmeId, string? Since) : IOperation<AcmeStatuses>;

public sealed record AcmeStatuses(IReadOnlyList<AcmeStatusChange> Changes);

// Acme numbers a message's changes from 1, in the order the carrier made them, whatever order they're read or delivered in.
public sealed record AcmeStatusChange(long Sequence, string Status);
// end-snippet

// begin-snippet: connection-partition-contract
// A payment Acme made for a tenant's account, kept in the mode it was made in: the scope the hook names, one of the tenant's
// own, which Levee holds the tenant's connection to.
[Operation("acme.payment", "acme-payments", Summary = "Keeps a payment Acme made for the tenant's account.", Internal = true,
    Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record KeepAcmePayment(string Scope, Guid Payment, decimal Amount) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Scope;
}
// end-snippet

// begin-snippet: inbound-poll-contract
// A page of one of Acme's feeds for the tenant's account, since a cursor: the read a connection's poll sends as the connection,
// in its own scope, so a billed read is the tenant's, and of the caller's own account, which no input names.
[Operation("acme.feed", "acme-events", Summary = "A page of one of Acme's feeds for the tenant's account.", Internal = true, CallerScoped = true,
    Errors = ["acme.unknown_connection"])]
public sealed record ReadAcmeFeed(string Feed, string? Cursor) : IOperation<AcmeFeedPage>;

public sealed record AcmeFeedPage(IReadOnlyList<AcmeFeedItem> Items, string? Next);

public sealed record AcmeFeedItem(string Id, Guid Note, string Message);
// end-snippet
