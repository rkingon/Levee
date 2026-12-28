using Levee;

namespace Examples.Contracts;

public sealed record TextRoute(string? Project);

// begin-snippet: parent-level-read
// What an organization's webhook sends first: at its organization's level, reading the organization's own rows (its
// keywords) and its route claims, and no project's.
[Operation("texts.route", "webhook", Summary = "Which of the organization's projects an inbound text goes to.", Level = ScopeLevel.Parent,
    Internal = true)]
public sealed record RouteText(string Line, string Phone, string Keyword) : IOperation<TextRoute>;
// end-snippet

// begin-snippet: inbound-filter-lookup
// What an organization's filter reads before a text is kept: one indexed read at its level, of its own lines alone.
[Operation("texts.holds_number", "webhook", Summary = "Whether one of the organization's lines is the number a text was sent to.", Level = ScopeLevel.Parent,
    Internal = true)]
public sealed record HoldsNumber(string Number) : IOperation<bool>;
// end-snippet

public sealed record TextReceived(bool Duplicate);

// begin-snippet: parent-handed-write
// Then the project's write: in the project the route chose, which the database holds to the webhook's organization. Its
// connection is its caller's, so no input names one.
[Operation("texts.receive", "webhook", Summary = "Writes an inbound text into its project, once per delivery across the organization.",
    Effects = Effects.Write, Idempotency = Idempotency.Idempotent, Internal = true, Errors = ["routing.elsewhere"])]
public sealed record ReceiveText(string Project, string EventId, string Line, string Phone, [property: Personal] string Body)
    : IOperation<TextReceived>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Project;
}
// end-snippet

public sealed record TextDelivery(Guid Id, string EventId, string State, string? Code, bool Replayable);

// begin-snippet: inbound-replay-contract
// An operator's look at the texts that didn't process, and a replay once the cause is fixed: platform operations, since an
// organization's deliveries are bound under its parent, whose own level writes nothing.
[Operation("texts.deliveries", "platform-admin", Summary = "The texts received since a time, and how each ended.", Platform = true)]
public sealed record ListTextDeliveries(DateTimeOffset Since) : IOperation<IReadOnlyList<TextDelivery>>;

[Operation("texts.replay", "platform-admin", Summary = "Processes a text that didn't process again.", Platform = true, Effects = Effects.Write,
    Idempotency = Idempotency.Idempotent, Errors = ["texts.not_replayable"])]
public sealed record ReplayText(Guid Delivery) : IOperation<Unit>;
// end-snippet
