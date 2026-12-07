namespace Examples.Kernel;

/// <summary>A campaign's own id: a write held to the campaign it read names it, and it must name one root.</summary>
public readonly record struct CampaignId(Guid Value);
