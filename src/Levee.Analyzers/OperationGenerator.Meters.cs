using Microsoft.CodeAnalysis;

namespace Levee.Analyzers;

public sealed partial class OperationGenerator
{
    private const string MeterAttribute = "Levee.MeterAttribute";

    /// <summary>
    /// The meters this assembly's adapter-side classes declare (an Adapter's, an Infrastructure's, a test's own), each well-formed
    /// one by its values, so a private, nested or generic declarer is registered all the same. LEVEE145 reports the rest.
    /// </summary>
    private static List<(string Name, string Unit, bool Recorded, string Declarer)> Meters(List<INamedTypeSymbol> own, Role role)
    {
        if (!(role is Role.Adapter or Role.Infrastructure || Roles.IsTest(role)))
        {
            return [];
        }
        return [.. own.SelectMany(t => t.GetAttributes()
                .Where(a => a.AttributeClass?.ToDisplayString() == MeterAttribute && a.ConstructorArguments.Length == 2)
                .Select(a => (Name: a.ConstructorArguments[0].Value as string, Unit: a.ConstructorArguments[1].Value as string,
                    Recorded: a.NamedArguments.FirstOrDefault(n => n.Key == "Recorded").Value.Value is true, Declarer: t.ToDisplayString()))
                .Where(m => MeterNames.IsName(m.Name) && MeterNames.IsUnit(m.Unit))
                .Select(m => (m.Name!, m.Unit!, m.Recorded, m.Declarer)))
            .Distinct()];
    }
}
