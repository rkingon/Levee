// fires: LEVEE215
// role: Contracts
using Levee;

namespace Examples.Wrong.Levee215;

// begin-snippet: levee215-wrong
// The agent says which agent it is: any agent's client could name a sibling's, so Levee refuses every client's call.
[Operation("agents.connections", "agent", Summary = "The agent's connections.")]
public sealed record AgentConnections(string Project, Guid Agent) : IOperation<IReadOnlyList<string>>, IScopedOperation, IHeldOperation
{
    string IScopedOperation.ScopeKey => Project;

    string? IHeldOperation.HolderKey => $"agent:{Agent}";
}
// end-snippet
