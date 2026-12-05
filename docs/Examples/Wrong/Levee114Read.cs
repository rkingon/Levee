// fires: LEVEE114
// role: Contracts
using Examples.Kernel;
using Levee;

namespace Examples.Wrong.Levee114Read;

// begin-snippet: levee114-read-wrong
// A read held to the version it reads: it writes nothing a newer version could be lost under.
[Operation("teams.roster", "member", Summary = "A team's roster, as of the version read.")]
public sealed record TeamRoster(Guid Team, string Tenant, uint Version) : IOperation<string>, IScopedOperation, IReadVersionedOperation<TeamId>
{
    string IScopedOperation.ScopeKey => Tenant;

    TeamId IReadVersionedOperation<TeamId>.ReadRootId => new(Team);

    uint IReadVersionedOperation<TeamId>.ReadVersion => Version;
}
// end-snippet
