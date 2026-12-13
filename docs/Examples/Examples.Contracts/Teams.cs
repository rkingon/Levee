using Examples.Kernel;
using Levee;

namespace Examples.Contracts;

public sealed record TeamView(Guid Id, string Name, uint Version);

public sealed record TeamChange(DateTimeOffset At, string Subject, string Operation);

[Operation("teams.history", "member", Summary = "Who changed a team, and when, oldest first.")]
public sealed record TeamHistory(Guid Team, string Tenant) : IOperation<IReadOnlyList<TeamChange>>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

// begin-snippet: versioned-edit
// Held to the version its caller saw (a view's Version): a repeat is stale, so it changes nothing.
[Operation("teams.rename", "member", Summary = "Renames a team, held to the version its caller saw.", Effects = Effects.Write,
    Idempotency = Idempotency.Idempotent, Errors = ["team.missing"])]
public sealed record RenameTeam(Guid Id, string Tenant, string Name, uint Version) : IOperation<TeamView>, IScopedOperation, IVersionedOperation<TeamId>
{
    string IScopedOperation.ScopeKey => Tenant;

    uint IVersionedOperation.ExpectedVersion => Version;

    TeamId IVersionedOperation<TeamId>.RootId => new(Id);
}
// end-snippet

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
