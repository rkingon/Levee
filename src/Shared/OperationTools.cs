using System.Text.Json;
using System.Text.Json.Nodes;

namespace Levee;

/// <summary>
/// An operation as a model's tool, whatever carries it (Levee.Mcp, Levee.Assistant, each compiling it): its name, description
/// and input schema from the contract, and the arguments a call sends, the inputs the server binds over the model's.
/// </summary>
internal static class OperationTools
{
    /// <summary>The operations a client may call as a tool: not internal, answering once.</summary>
    public static bool Callable(OperationDescriptor descriptor) => !descriptor.Internal && !descriptor.Streams;

    public static string Name(OperationDescriptor descriptor) => descriptor.Name.Replace('.', '_');

    public static string Description(OperationDescriptor descriptor) => string.IsNullOrWhiteSpace(descriptor.Summary) ? descriptor.Name : descriptor.Summary;

    /// <summary>The input's schema, less <paramref name="bound"/>, in any casing: the model is never asked for what the server fills.</summary>
    public static JsonNode Schema(OperationDescriptor descriptor, IReadOnlyCollection<string> bound) =>
        Less(LeveeJson.Schema(descriptor.InputType, LeveeJson.Options), bound);

    /// <summary><paramref name="schema"/> itself, less <paramref name="bound"/>, in any casing.</summary>
    public static JsonNode Less(JsonNode schema, IReadOnlyCollection<string> bound)
    {
        if (schema is JsonObject root)
        {
            (root["properties"] as JsonObject)?.ToList().Where(p => bound.Contains(p.Key, StringComparer.OrdinalIgnoreCase)).ToList().ForEach(p => ((JsonObject)root["properties"]!).Remove(p.Key));
            if (root["required"] is JsonArray required)
            {
                foreach (var name in required.Where(n => n is not null && bound.Contains(n.GetValue<string>(), StringComparer.OrdinalIgnoreCase)).ToList())
                {
                    required.Remove(name);
                }
            }
        }
        return schema;
    }

    /// <summary>The input's members by their wire names, matched in any casing as the wire binds them.</summary>
    public static HashSet<string> Inputs(OperationDescriptor descriptor) =>
        LeveeJson.Schema(descriptor.InputType, LeveeJson.Options)["properties"] is JsonObject properties
            ? properties.Select(p => p.Key).ToHashSet(StringComparer.OrdinalIgnoreCase)
            : new HashSet<string>(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The input a call sends: <paramref name="arguments"/> less anything named as one of <paramref name="bound"/> (in any casing:
    /// the wire binds names case-insensitively, so "TEXT" would reach a bound "text"), then each bound input this operation takes
    /// (<paramref name="takes"/>) from <paramref name="values"/>. One with no value throws <paramref name="missing"/>'s message:
    /// every bound input is the server's to fill.
    /// </summary>
    public static JsonElement Arguments(IEnumerable<KeyValuePair<string, JsonElement>>? arguments, IReadOnlyCollection<string> bound, ISet<string> takes,
        IReadOnlyDictionary<string, JsonElement>? values, Func<string, string> missing)
    {
        var merged = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var (name, value) in arguments ?? [])
        {
            if (!bound.Contains(name, StringComparer.OrdinalIgnoreCase))
            {
                merged[name] = value;
            }
        }
        // Only the inputs this operation takes: a binding for one tool's input isn't another's to carry.
        foreach (var name in bound.Where(takes.Contains))
        {
            if (values is null || !values.TryGetValue(name, out var value))
            {
                throw new InvalidOperationException(missing(name));
            }
            merged[name] = value;
        }
        return JsonSerializer.SerializeToElement(merged, LeveeJson.Options);
    }

    /// <summary>Two operations that would be one tool: a projection refuses to start with either.</summary>
    public static void RefuseClash<T>(IEnumerable<T> tools, Func<T, string> name, Func<T, OperationDescriptor> descriptor, string surface)
    {
        if (tools.GroupBy(name, StringComparer.Ordinal).FirstOrDefault(g => g.Count() > 1) is { } clash)
        {
            throw new InvalidOperationException(
                $"{string.Join(" and ", clash.Select(t => descriptor(t).Name))} would both be the {surface} tool {clash.Key}: rename one operation.");
        }
    }
}
