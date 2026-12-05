namespace Examples.Kernel;

/// <summary>A household's own id: a write held to the household it read names it, and it must name one root.</summary>
public readonly record struct HouseholdId(Guid Value);
