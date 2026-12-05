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

// begin-snippet: read-versioned-operation
// A note of a team's roster, derived from the team as it was read: held to that version, so an older, slower one never
// lands over a newer one.
[Operation("teams.publish_roster", "member", Summary = "Writes a note of a team's roster, as of the version read.", Effects = Effects.Write,
    Idempotency = Idempotency.Conflicts, Errors = ["team.missing"])]
public sealed record PublishRoster(Guid Team, string Tenant, uint Version, Guid Note) : IOperation<Unit>, IScopedOperation, IReadVersionedOperation<TeamId>
{
    string IScopedOperation.ScopeKey => Tenant;

    TeamId IReadVersionedOperation<TeamId>.ReadRootId => new(Team);

    uint IReadVersionedOperation<TeamId>.ReadVersion => Version;
}
// end-snippet
