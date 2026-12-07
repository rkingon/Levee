namespace Examples.Kernel;

/// <summary>A plan's own id: a write held to the plan it read names it, and it must name one root.</summary>
public readonly record struct PlanId(Guid Value);
