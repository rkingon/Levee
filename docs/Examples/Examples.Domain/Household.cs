using Examples.Kernel;
using Levee;

namespace Examples.Domain;

// begin-snippet: derived-root
/// <summary>
/// A household's finances, what its forecast is computed from. <see cref="InputsVersion"/> counts the changes the forecast
/// depends on, and nothing else: a rename moves the household's <see cref="Version"/>, not it.
/// </summary>
public sealed class Household : IAggregateRoot
{
    private Household(HouseholdId id, string tenant, string name, decimal monthlySavings, decimal savings)
    {
        Id = id;
        Tenant = tenant;
        Name = name;
        MonthlySavings = monthlySavings;
        Savings = savings;
        InputsVersion = 1;
    }

    public HouseholdId Id { get; private set; }

    public string Tenant { get; private set; }

    public string Name { get; private set; }

    public decimal MonthlySavings { get; private set; }

    public decimal Savings { get; private set; }

    public int InputsVersion { get; private set; }

    public uint Version { get; private set; }

    public static Household Open(HouseholdId id, string tenant, string name, decimal monthlySavings, decimal savings) =>
        new(id, tenant, name, monthlySavings, savings);

    public void Rename(string name) => Name = name;

    /// <summary>Whether the inputs changed: only then is there a forecast to recompute.</summary>
    public bool Revise(decimal monthlySavings, decimal savings)
    {
        if (monthlySavings == MonthlySavings && savings == Savings)
        {
            return false;
        }
        MonthlySavings = monthlySavings;
        Savings = savings;
        InputsVersion++;
        return true;
    }
}
// end-snippet

/// <summary>What a forecast was computed from: the household's inputs, and the app's engine and policy, by version.</summary>
public sealed record ForecastFingerprint(int Inputs, int Engine, int Policy);
