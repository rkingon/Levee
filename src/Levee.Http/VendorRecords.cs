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

    /// <summary>
    /// <paramref name="body"/> read as <paramref name="type"/>, one of the vendor's records, by the provider's strict wire: the
    /// one read an action's answer and a recording of it are both held to. Null where it isn't one, with what refused it
    /// (the wire's refusal, a converter's, a record's constructor refusing a value) where something did.
    /// </summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1031", Justification = "Whatever reading a vendor's body throws is the body refused.")]
    public static object? Read(byte[] body, Type type, System.Text.Json.JsonSerializerOptions wire, out Exception? refused)
    {
        try
        {
            refused = null;
            return System.Text.Json.JsonSerializer.Deserialize(body, type, wire);
        }
        catch (Exception e)
        {
            refused = e;
            return null;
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

    /// <summary>
    /// The first member the wire writes that a form can't hold as one value, or null: a public property with a public getter,
    /// and any property or field marked <c>[JsonInclude]</c>, unless <c>[JsonIgnore]</c> says always, as LEVEE023 reads them.
    /// </summary>
    private static string? NotForm(Type type)
    {
        const BindingFlags instance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        var members = type.GetProperties(instance)
            .Where(p => p.GetIndexParameters().Length == 0 && (p.GetMethod is { IsPublic: true } || p.IsDefined(typeof(JsonIncludeAttribute), inherit: true)))
            .Select(p => (Member: (MemberInfo)p, Type: p.PropertyType))
            .Concat(type.GetFields(instance).Where(f => f.IsDefined(typeof(JsonIncludeAttribute), inherit: true)).Select(f => (Member: (MemberInfo)f, Type: f.FieldType)));
        return members
            .Where(m => m.Member.GetCustomAttribute<JsonIgnoreAttribute>(inherit: true) is not { Condition: JsonIgnoreCondition.Always })
            .FirstOrDefault(m => (Nullable.GetUnderlyingType(m.Type) ?? m.Type) is var value
                && !VendorBodies.FormValue(value.FullName ?? value.Name, value.IsEnum,
                    m.Member.IsDefined(typeof(JsonConverterAttribute), inherit: true) || value.IsDefined(typeof(JsonConverterAttribute), inherit: false)))
            .Member?.Name;
    }

    private static bool Admits(Type type) => VendorBodies.Admits(type.FullName ?? type.Name, IsRecordClass(type),
        VendorBodies.Root(type.IsDefined(typeof(JsonConverterAttribute), inherit: false), typeof(IEnumerable).IsAssignableFrom(type)));

    /// <summary>
    /// A record class, by what only the compiler writes into one: its <c>&lt;Clone&gt;$</c> method, a name no source can
    /// declare. A record struct has none, and is outside the rule, as it is outside the contract language.
    /// </summary>
    private static bool IsRecordClass(Type type) =>
        type.IsClass && type.GetMethod("<Clone>$", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic) is not null;
}
