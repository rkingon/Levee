using System.Collections.Concurrent;
using System.ComponentModel;
using System.Reflection;

namespace Levee;

/// <summary>
/// On a Contracts assembly: the type that holds its data dictionary, a static class whose <c>const string</c> fields are
/// wire names, each marked <see cref="DescriptionAttribute"/>. A member of one of the assembly's records with no
/// <c>[Description]</c> of its own is described by the term its wire name is, in the published catalog and in every schema
/// a projection shows (MCP's tools, <c>/ops</c>), so a field is described once, where the app's vocabulary is kept.
/// </summary>
[AttributeUsage(AttributeTargets.Assembly, Inherited = false)]
[Brief("Field descriptions kept in one data dictionary, not on each member",
    Shape = "[assembly: Vocabulary(typeof(<YourTerms>))] in Contracts, naming a static class whose const strings are wire names, each [Description(\"...\")]: a member with no [Description] of its own is described by its wire name's term in catalog.json, MCP's tool schemas and /ops. A description's change is never breaking.",
    Index = "`[assembly: Vocabulary(typeof(<YourTerms>))]` in Contracts: each term a const wire name with its `[Description]`",
    Doc = "docs/clients.md#Field descriptions")]
public sealed class VocabularyAttribute(Type terms) : Attribute
{
    public Type Terms { get; } = terms;
}

/// <summary>The terms each assembly's vocabulary describes, by wire name, read once: what the generator reads from the source, read from metadata.</summary>
internal static class Vocabularies
{
    private static readonly ConcurrentDictionary<Assembly, IReadOnlyDictionary<string, string>> ByAssembly = new();

    /// <summary>The description of <paramref name="wireName"/> in the vocabulary of the assembly that declares <paramref name="declaring"/>, or null.</summary>
    public static string? Describe(Type? declaring, string wireName) =>
        declaring is not null && ByAssembly.GetOrAdd(declaring.Assembly, Read).TryGetValue(wireName, out var text) ? text : null;

    private static IReadOnlyDictionary<string, string> Read(Assembly assembly)
    {
        var terms = new Dictionary<string, string>(StringComparer.Ordinal);
        if (assembly.GetCustomAttribute<VocabularyAttribute>()?.Terms is not { } holder)
        {
            return terms;
        }
        foreach (var field in holder.GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static).Where(f => f.IsLiteral))
        {
            // The attribute as written, as the generator reads it: a subclass's own Description runs code the build never does.
            if (field.GetRawConstantValue() is string wire
                && field.GetCustomAttributesData().FirstOrDefault(a => a.AttributeType == typeof(DescriptionAttribute)) is { ConstructorArguments: [{ Value: string { Length: > 0 } text }] })
            {
                terms.TryAdd(wire, text);
            }
        }
        return terms;
    }
}
