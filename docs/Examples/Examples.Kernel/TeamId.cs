namespace Examples.Kernel;

/// <summary>
/// A team's own id: notes are keyed by a Guid too, so a team's id is a type of its own, and each names one root. In Kernel, so
/// a contract held to a team's version names the root it edits by it.
/// </summary>
public readonly record struct TeamId(Guid Value);
