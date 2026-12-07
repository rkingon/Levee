using Examples.Kernel;
using Levee;

namespace Examples.Domain;

// begin-snippet: derived-root
/// <summary>
/// A plan: its rate and its budget are what its estimate is computed from; its name isn't. The model names which are its
/// inputs, so the plan keeps no count of its own of the changes its estimate depends on.
/// </summary>
public sealed class Plan : IAggregateRoot
{
    private Plan(PlanId id, string tenant, string name, decimal rate, decimal budget)
    {
        Id = id;
        Tenant = tenant;
        Name = name;
        Rate = rate;
        Budget = budget;
    }

    public PlanId Id { get; private set; }

    public string Tenant { get; private set; }

    public string Name { get; private set; }

    public decimal Rate { get; private set; }

    public decimal Budget { get; private set; }

    public uint Version { get; private set; }

    public static Plan Open(PlanId id, string tenant, string name, decimal rate, decimal budget) => new(id, tenant, name, rate, budget);

    public void Rename(string name) => Name = name;

    /// <summary>Whether the inputs changed: only then is there an estimate to recompute.</summary>
    public bool Revise(decimal rate, decimal budget)
    {
        if (rate == Rate && budget == Budget)
        {
            return false;
        }
        Rate = rate;
        Budget = budget;
        return true;
    }
}
// end-snippet
