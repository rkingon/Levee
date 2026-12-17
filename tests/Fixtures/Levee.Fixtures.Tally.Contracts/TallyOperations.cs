[assembly: Levee.AccessWord("levee.tally.read", "See how many lines each tenant noted")]
[assembly: Levee.AccessWord("levee.tally.write", "Forget a line a tenant noted")]

namespace Levee.Fixtures.Tally;

/// <summary>A tenant's tally, for the platform's staff: the tally's own operation, in the catalog wherever the tally is composed.</summary>
[LeveeModuleOperation("tally")]
[Operation("levee.tally.count_in", "levee.tally.read", Summary = "How many lines a tenant noted.")]
public sealed record CountTallyIn(string Tenant) : IOperation<long>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

/// <summary>Forgets one of a tenant's lines: what can't be taken back, so a person approves each call.</summary>
[LeveeModuleOperation("tally")]
[Operation("levee.tally.forget", "levee.tally.write", Summary = "Forgets one line a tenant noted.", Effects = Effects.Write, Idempotency = Idempotency.Idempotent,
    Destructive = true, Errors = [TallyErrors.Unknown])]
public sealed record ForgetTally(Guid Id, string Tenant) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

public static class TallyErrors
{
    /// <summary>No line of the tenant's has that id: nothing was forgotten.</summary>
    public const string Unknown = "tally.unknown";
}
