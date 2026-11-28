using System.Collections.Concurrent;
using System.Reflection;

namespace Levee.Http;

/// <summary>
/// <see cref="VendorBodies"/>' rule, held however the type was named (a generic helper, reflection) before the vendor is
/// sent anything; LEVEE023 holds the same at the build.
/// </summary>
internal static class VendorRecords
{
    private static readonly ConcurrentDictionary<Type, bool> Records = new();

    public static void Hold(Type type)
    {
        if (type != typeof(Unit) && !Records.GetOrAdd(type, IsRecordClass))
        {
            throw new InvalidOperationException($"{type.Name} is sent or read as a vendor's body: {VendorBodies.Refusal}.");
        }
    }

    /// <summary>
    /// A record class, by what only the compiler writes into one: its <c>&lt;Clone&gt;$</c> method, a name no source can
    /// declare. A record struct has none, and is outside the rule, as it is outside the contract language.
    /// </summary>
    private static bool IsRecordClass(Type type) =>
        type.IsClass && type.GetMethod("<Clone>$", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic) is not null;
}
