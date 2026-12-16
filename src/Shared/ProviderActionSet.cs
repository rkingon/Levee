using System.Reflection;

namespace Levee;

/// <summary>
/// A provider client's actions, by one selection compiled into Levee.Http, which finds a send's action by the name of the
/// method it's in (<c>CallerMemberName</c>), and into the tool's diagram, which reads the same types through a
/// <c>MetadataLoadContext</c>. One rule: an action is a method a send from finds it by. So its own methods, static or not,
/// and the instance methods it inherits but a base's private ones, an overridden method standing as its override, each
/// where <c>[ProviderAction]</c> is on that very method (the attribute isn't inherited); never an inherited static, which
/// reflection doesn't hand the client without flattening, nor an explicit interface implementation, which reflection names
/// <c>Interface.Method</c> where its send says <c>Method</c>. The analyzers select the same from symbols
/// (<c>ProviderActionMethods</c>).
/// </summary>
internal static class ProviderActionSet
{
    public const string ActionAttribute = "Levee.Http.ProviderActionAttribute";

    public const string DeliversAttribute = "Levee.Http.DeliversAttribute";

    private const BindingFlags Members = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

    // An explicit implementation's name is its interface's and its own, dotted; no method C# names otherwise has a dot.
    public static IReadOnlyList<MethodInfo> Of(Type client) =>
        [.. client.GetMethods(Members).Where(m => !m.Name.Contains('.', StringComparison.Ordinal) && Declares(m, ActionAttribute))];

    /// <summary>Whether every action is a declared delivery, which its capture answers in Development; false for none.</summary>
    public static bool AllDelivered(Type client) => Of(client) is { Count: > 0 } actions && actions.All(m => Declares(m, DeliversAttribute));

    /// <summary>By the attribute's name, as a metadata-only load reads it.</summary>
    public static bool Declares(MethodInfo method, string attribute) => method.GetCustomAttributesData().Any(d => d.AttributeType.FullName == attribute);
}
