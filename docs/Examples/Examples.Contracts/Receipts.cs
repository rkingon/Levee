using Levee;

namespace Examples.Contracts;

// Run as a job, at least once: the printer holds a print to no key, so the receipt is printed once by a marker of Levee's.
[Operation("orders.print_receipt", "member", Summary = "Prints an order's receipt at the tenant's shop.", Internal = true,
    Effects = Effects.Write | Effects.External, Idempotency = Idempotency.Idempotent)]
public sealed record PrintReceipt(Guid OrderId, string Tenant, string SendId) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}
