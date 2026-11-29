// fires: LEVEE104
// role: Contracts
using Levee;

namespace Examples.Wrong.Levee104;

// begin-snippet: levee104-wrong
[Operation("players.get", "member", Summary = "A player.", Unscoped = true)]
public sealed record GetPlayer(Guid Id) : IOperation<PlayerView>;

// Was PlayerView(Guid Id, string Name, int Score = 0): score retired, then taken again by another shape.
[Retired("score")]
public sealed record PlayerView(Guid Id, string Name, string Score);
// end-snippet
