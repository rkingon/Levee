using Examples.Kernel;
using Levee;

namespace Examples.Domain;

// begin-snippet: derived-root
/// <summary>
/// A campaign: its rate and its allowance are what its estimate is computed from; its name isn't. The model names which are its
/// inputs, so the campaign keeps no count of its own of the changes its estimate depends on.
/// </summary>
public sealed class Campaign : IAggregateRoot
{
    private Campaign(CampaignId id, string tenant, string name, decimal rate, decimal allowance)
    {
        Id = id;
        Tenant = tenant;
        Name = name;
        Rate = rate;
        Allowance = allowance;
    }

    public CampaignId Id { get; private set; }

    public string Tenant { get; private set; }

    public string Name { get; private set; }

    public decimal Rate { get; private set; }

    public decimal Allowance { get; private set; }

    public uint Version { get; private set; }

    public static Campaign Open(CampaignId id, string tenant, string name, decimal rate, decimal allowance) => new(id, tenant, name, rate, allowance);

    public void Rename(string name) => Name = name;

    /// <summary>Whether the inputs changed: only then is there an estimate to recompute.</summary>
    public bool Revise(decimal rate, decimal allowance)
    {
        if (rate == Rate && allowance == Allowance)
        {
            return false;
        }
        Rate = rate;
        Allowance = allowance;
        return true;
    }
}
// end-snippet
