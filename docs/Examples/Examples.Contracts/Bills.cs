using Levee;

namespace Examples.Contracts;

[Operation("bills.issue_due", "member", Summary = "Queues a job to issue each bill that's due.", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record IssueDueBills(string Tenant) : IOperation<int>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

[Operation("bills.issue", "member", Summary = "Issues one bill, once.", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record IssueBill(string Tenant, Guid Id) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}
