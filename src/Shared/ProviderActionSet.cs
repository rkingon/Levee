using System.Reflection;

namespace Levee;

/// <summary>
/// A provider client's actions, by one selection compiled into Levee.Http, which finds a send's action by the method it's
/// in, and into the tool's diagram, which reads the same types through a <c>MetadataLoadContext</c>: its own methods, static
/// or not, and the instance methods it inherits but a base's private ones, an overridden method standing as its override,
/// each an action where <c>[ProviderAction]</c> is on that very method (the attribute isn't inherited). An inherited static
/// isn't one: reflection doesn't hand it to the client without flattening, so a send from it finds no action. The analyzers
/// select the same from symbols (<c>ProviderActionMethods</c>).
/// </summary>
internal static class ProviderActionSet
{
    public const string ActionAttribute = "Levee.Http.ProviderActionAttribute";

    public const string DeliversAttribute = "Levee.Http.DeliversAttribute";

    private const BindingFlags Members = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

    public static IReadOnlyList<MethodInfo> Of(Type client) => [.. client.GetMethods(Members).Where(m => Declares(m, ActionAttribute))];

    /// <summary>Whether every action is a declared delivery, which its capture answers in Development; false for none.</summary>
    public static bool AllDelivered(Type client) => Of(client) is { Count: > 0 } actions && actions.All(m => Declares(m, DeliversAttribute));

    /// <summary>By the attribute's name, as a metadata-only load reads it.</summary>
    public static bool Declares(MethodInfo method, string attribute) => method.GetCustomAttributesData().Any(d => d.AttributeType.FullName == attribute);
}
