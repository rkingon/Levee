using System.Collections.Concurrent;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace Levee.Http;

/// <summary>
/// What a vendor's body may be: one of its records, an object whose members carry its marks, so what's logged of it is what
/// they redact. Not a value written whole (a string, a <c>JsonElement</c>), which no mark names, nor a collection at its
/// root, nor a record that gathers what the vendor sent into extension data, which the redactor can't see into. LEVEE023
/// holds the same at the build; this holds it however the type was named, before the vendor is sent anything.
/// </summary>
internal static class VendorRecords
{
    private static readonly ConditionalWeakTable<JsonSerializerOptions, ConcurrentDictionary<Type, string?>> Refusals = [];

    public static void Hold(Type type, JsonSerializerOptions wire)
    {
        if (Refusals.GetOrCreateValue(wire).GetOrAdd(type, t => Refusal(t, wire)) is { } refusal)
        {
            throw new InvalidOperationException(refusal);
        }
    }

    private static string? Refusal(Type type, JsonSerializerOptions wire)
    {
        var info = wire.GetTypeInfo(type);
        if (info.Kind != JsonTypeInfoKind.Object || type == typeof(object))
        {
            return $"{type.Name} is a vendor's body, and isn't one of the vendor's records: the log redacts a body by its record's [Secret] and [Personal] marks, "
                + $"and {type.Name} has no members of its own to mark. Fix: declare the body as a record of the vendor's "
                + "(internal sealed record AcmeQuote(string Part, [property: Personal] string Email)); a body with nothing to read is Unit.";
        }
        return Gathered(info, wire, []) is { } member
            ? $"{type.Name} is a vendor's body, and {member} gathers what the vendor sent into [JsonExtensionData]: members no record declares, which no mark can name. "
                + "Fix: declare on the record each member the action reads (one the record doesn't name is skipped), and take the extension data off."
            : null;
    }

    private static string? Gathered(JsonTypeInfo info, JsonSerializerOptions wire, HashSet<Type> seen)
    {
        if (!seen.Add(info.Type))
        {
            return null;
        }
        var reached = (info.Kind == JsonTypeInfoKind.Object ? info.Properties : [])
            .Select(p => p.IsExtensionData ? $"{info.Type.Name}.{(p.AttributeProvider as MemberInfo)?.Name ?? p.Name}" : Gathered(wire.GetTypeInfo(p.PropertyType), wire, seen))
            .Concat((info.PolymorphismOptions?.DerivedTypes ?? []).Select(d => Gathered(wire.GetTypeInfo(d.DerivedType), wire, seen)));
        return (info.ElementType is { } element ? Gathered(wire.GetTypeInfo(element), wire, seen) : null) ?? reached.FirstOrDefault(g => g is not null);
    }
}
