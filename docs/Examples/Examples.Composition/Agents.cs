using Levee;

namespace Examples.Composition;

// begin-snippet: held-principal
// An app's agent, as the Host authenticates its credential: its project is its scope and the agent its holder there, so every
// table held by holder shows it its own rows and the project's unheld ones, never a sibling agent's.
internal sealed record AgentCaller(string Project, Guid Agent) : Principal($"agent/{Agent}"), IScopedPrincipal, IHeldPrincipal
{
    string IScopedPrincipal.ScopeKey => Project;

    string IHeldPrincipal.Holder => $"agent:{Agent}";
}
// end-snippet
