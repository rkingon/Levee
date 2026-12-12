using Levee;

namespace Examples.Contracts;

// begin-snippet: brief-of-the-app
// What an agent working in the app reads in `dotnet levee brief`, beside Levee's shapes: the app's own shape for a need.
[Brief("Billing a tenant for what's due",
    Shape = "Send IssueDueBills(tenant) as a member, on a schedule or a button: it queues one job per due bill, each issuing it once; never issue a bill from a handler of your own.",
    Index = "`IssueDueBills` sent as a member",
    Doc = "docs/aggregates.md#A rule across rows, without a row lock")]
[Operation("bills.issue_due", "member", Summary = "Queues a job to issue each bill that's due.", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record IssueDueBills(string Tenant) : IOperation<int>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}
// end-snippet

[Operation("bills.issue", "member", Summary = "Issues one bill, once.", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record IssueBill(string Tenant, Guid Id) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}
