using Levee;

namespace Examples.Onboarding.Contracts;

public sealed record ChecklistView(Guid Id, string Title, bool Done);

[Operation("onboarding.start", "member", Summary = "Starts a tenant's onboarding checklist.", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record StartChecklist(Guid Id, string Tenant, string Title) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

[Operation("onboarding.checklist", "member", Summary = "A tenant's onboarding checklist.", Errors = ["checklist.missing"])]
public sealed record ChecklistOf(Guid Id, string Tenant) : IOperation<ChecklistView>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}
