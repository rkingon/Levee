using Levee;

namespace Examples.Contracts;

[Operation("assistant.usage", "member", Summary = "What a tenant's drafts used of the assistant in a month (2026-11), per meter.", Errors = ["assistant.month"])]
public sealed record AssistantUsage(string Tenant, string Month) : IOperation<IReadOnlyList<UsageLine>>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

public sealed record UsageLine(string Meter, string Unit, decimal Quantity);
