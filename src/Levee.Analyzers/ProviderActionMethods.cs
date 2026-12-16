using Microsoft.CodeAnalysis;

namespace Levee.Analyzers;

/// <summary>
/// A provider's actions as Levee.Http's <c>ProviderActionSet</c> selects them by reflection at run time, here from symbols:
/// its own methods, static or not, and the instance methods it inherits but a base's private ones, an overridden method
/// standing as its override, each an action where <c>[ProviderAction]</c> is on that very method (the attribute isn't
/// inherited). Neither an inherited static nor an explicit interface implementation (not <see cref="MethodKind.Ordinary"/>)
/// is one: a send from either finds no action at run time. What LEVEE205 and LEVEE206 judge and the stand-in's interface
/// answers, so the build and the Host's start hold the same set.
/// </summary>
internal static class ProviderActionMethods
{
    public const string ActionAttribute = "Levee.Http.ProviderActionAttribute";

    public const string DeliversAttribute = "Levee.Http.DeliversAttribute";

    /// <summary>The provider's actions, its own first in declaration order, then each base's.</summary>
    public static IReadOnlyList<IMethodSymbol> Of(INamedTypeSymbol provider)
    {
        var actions = new List<IMethodSymbol>();
        var overridden = new HashSet<IMethodSymbol>(SymbolEqualityComparer.Default);
        for (var type = provider; type is not null && type.SpecialType != SpecialType.System_Object; type = type.BaseType)
        {
            var own = SymbolEqualityComparer.Default.Equals(type, provider);
            foreach (var method in type.GetMembers().OfType<IMethodSymbol>().Where(m => m.MethodKind == MethodKind.Ordinary))
            {
                if (overridden.Contains(method.OriginalDefinition))
                {
                    continue;
                }
                for (var replaced = method.OverriddenMethod; replaced is not null; replaced = replaced.OverriddenMethod)
                {
                    overridden.Add(replaced.OriginalDefinition);
                }
                if ((own || (method.DeclaredAccessibility != Accessibility.Private && !method.IsStatic)) && Has(method, ActionAttribute))
                {
                    actions.Add(method);
                }
            }
        }
        return actions;
    }

    /// <summary>Whether every action is a declared delivery, which its capture answers in Development; false for none.</summary>
    public static bool AllDelivered(INamedTypeSymbol provider) => Of(provider) is { Count: > 0 } actions && actions.All(m => Has(m, DeliversAttribute));

    public static bool Has(IMethodSymbol method, string attribute) => method.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == attribute);
}
