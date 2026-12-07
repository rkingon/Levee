using Levee;

namespace Examples.Contracts;

public sealed record ShortCodeRoute(string? Project);

// begin-snippet: inbound-handoff-contract
// The platform's own short code, one number every project shares: which project a texted keyword belongs to, read across every
// scope, then the text written into that project's live scope, where Levee holds the delivery once it's handed there.
[Operation("short_code.route", "system", Summary = "Which project a keyword texted to the platform's short code belongs to.", Platform = true,
    Internal = true)]
public sealed record RouteShortCodeText(string Keyword) : IOperation<ShortCodeRoute>;

[Operation("short_code.receive", "system", Summary = "Writes a text sent to the platform's short code into the project it was routed to.",
    Effects = Effects.Write, Idempotency = Idempotency.Idempotent, Internal = true)]
public sealed record ReceiveShortCodeText(string Scope, string Connection, string EventId, string Phone, [property: Personal] string Body)
    : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Scope;
}
// end-snippet
