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

public sealed record TextReceived(bool Duplicate);

// begin-snippet: parent-handed-write
// Then the project's write: in the project the route chose, which the database holds to the webhook's organization.
[Operation("texts.receive", "webhook", Summary = "Writes an inbound text into its project, once per delivery across the organization.",
    Effects = Effects.Write, Idempotency = Idempotency.Idempotent, Internal = true, Errors = ["routing.elsewhere"])]
public sealed record ReceiveText(string Project, string Connection, string EventId, string Line, string Phone, [property: Personal] string Body)
    : IOperation<TextReceived>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Project;
}
// end-snippet
