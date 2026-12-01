using System.Collections;
using System.Collections.Concurrent;
using System.Reflection;
using System.Text.Json.Serialization;

namespace Levee.Http;

/// <summary>
/// <see cref="VendorBodies"/>' rule, held however the type was named (a generic helper, reflection) before the vendor is
/// sent anything; LEVEE023 holds the same at the build, from the same facts.
/// </summary>
internal static class VendorRecords
{
    private static readonly ConcurrentDictionary<Type, bool> Admitted = new();

    public static void Hold(Type type)
    {
        if (!Admitted.GetOrAdd(type, Admits))
        {
            throw new InvalidOperationException($"{type.Name} is sent or read as a vendor's body: {VendorBodies.Refusal}.");
        }
    }

    private static readonly ConcurrentDictionary<Type, string?> Forms = new();

    /// <summary>A body sent as a form: every member the wire writes one value (<see cref="VendorBodies.FormValue"/>), as LEVEE023 holds it.</summary>
    public static void HoldForm(Type type)
    {
        if (Forms.GetOrAdd(type, NotForm) is { } member)
        {
            throw new InvalidOperationException($"{type.Name} is sent as a vendor's form, and its member {member} isn't one value: {VendorBodies.FormRefusal}.");
        }
    }

    /// <summary>The first member the wire writes that a form can't hold as one value, or null.</summary>
    private static string? NotForm(Type type) => type.GetProperties(BindingFlags.Instance | BindingFlags.Public)
        .Where(p => p.GetMethod is { IsPublic: true } && p.GetIndexParameters().Length == 0 && !p.IsDefined(typeof(JsonIgnoreAttribute), inherit: true))
        .FirstOrDefault(p => (Nullable.GetUnderlyingType(p.PropertyType) ?? p.PropertyType) is var value
            && !VendorBodies.FormValue(value.FullName ?? value.Name, value.IsEnum,
                p.IsDefined(typeof(JsonConverterAttribute), inherit: true) || value.IsDefined(typeof(JsonConverterAttribute), inherit: false)))?.Name;

    private static bool Admits(Type type) => VendorBodies.Admits(type.FullName ?? type.Name, IsRecordClass(type),
        VendorBodies.Root(type.IsDefined(typeof(JsonConverterAttribute), inherit: false), typeof(IEnumerable).IsAssignableFrom(type)));

    /// <summary>
    /// A record class, by what only the compiler writes into one: its <c>&lt;Clone&gt;$</c> method, a name no source can
    /// declare. A record struct has none, and is outside the rule, as it is outside the contract language.
    /// </summary>
    private static bool IsRecordClass(Type type) =>
        type.IsClass && type.GetMethod("<Clone>$", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic) is not null;
}
