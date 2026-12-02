using Examples.Kernel;
using Levee;

namespace Examples.Contracts;

public sealed record TeamView(Guid Id, string Name, uint Version);

[Operation("teams.rename", "member", Summary = "Renames a team, held to the version its caller saw.", Effects = Effects.Write,
    Idempotency = Idempotency.Conflicts, Errors = ["team.missing"])]
public sealed record RenameTeam(Guid Id, string Tenant, string Name, uint Version) : IOperation<TeamView>, IScopedOperation, IVersionedOperation<TeamId>
{
    string IScopedOperation.ScopeKey => Tenant;

    uint IVersionedOperation.ExpectedVersion => Version;

    TeamId IVersionedOperation<TeamId>.RootId => new(Id);
}
