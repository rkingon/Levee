using Examples.Kernel;
using Levee;

namespace Examples.Contracts;

// begin-snippet: quota-by-member
// Anyone may join, three times a day per address, whoever sends it: counted by the address its value object normalized, and
// kept under a keyed digest of it, never the address.
[Operation("waitlist.join", "anyone", Summary = "Joins the waitlist with an email address.", Unscoped = true, Effects = Effects.Write,
    Idempotency = Idempotency.Idempotent)]
[Quota("waitlist.joins", By = QuotaBy.Member, Member = nameof(Address), Limit = 3, WindowSeconds = 86400)]
public sealed record JoinWaitlist([property: Personal] EmailAddress Address) : IOperation<Unit>;
// end-snippet
