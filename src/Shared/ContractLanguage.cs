namespace Levee;

/// <summary>
/// The contract language's types, by metadata name: one definition, compiled into both LEVEE104 and the catalog's check at
/// start, so what the build allows and what a host starts with can't drift apart.
/// </summary>
internal static class ContractLanguage
{
    /// <summary>
    /// Values the wire writes as one JSON scalar and reads back as written, each with the name the published catalog
    /// (<c>catalog.json</c>) gives it: a name with no dot, so it never reads as a type of the app's.
    /// </summary>
    public static readonly Dictionary<string, string> ScalarNames = new(StringComparer.Ordinal)
    {
        ["System.String"] = "string", ["System.Char"] = "char", ["System.Boolean"] = "bool", ["System.Byte"] = "byte", ["System.SByte"] = "sbyte",
        ["System.Int16"] = "short", ["System.UInt16"] = "ushort", ["System.Int32"] = "int", ["System.UInt32"] = "uint", ["System.Int64"] = "long",
        ["System.UInt64"] = "ulong", ["System.Single"] = "float", ["System.Double"] = "double", ["System.Decimal"] = "decimal", ["System.Guid"] = "Guid",
        ["System.DateOnly"] = "DateOnly", ["System.TimeOnly"] = "TimeOnly", ["System.TimeSpan"] = "TimeSpan", ["System.DateTime"] = "DateTime",
        ["System.DateTimeOffset"] = "DateTimeOffset", ["System.Uri"] = "Uri", ["System.Version"] = "Version", ["Levee.Unit"] = "Unit",
    };

    /// <summary>
    /// The catalog's name for <c>byte[]</c>, the one collection the wire writes as a scalar: System.Text.Json writes it as a
    /// base64 string, where any other array or list is an array. Named apart, so a <c>byte[]</c> changed to a
    /// <c>List&lt;byte&gt;</c> is a change of type. (<c>Memory&lt;byte&gt;</c>, written the same way, is outside the language.)
    /// </summary>
    public const string BinaryName = "bytes";

    /// <summary>Values the wire writes as one JSON scalar and reads back as written, by metadata name.</summary>
    public static readonly HashSet<string> Scalars = new(ScalarNames.Keys, StringComparer.Ordinal);

    /// <summary>Collections the wire builds back as it writes them: one dimension, and a dictionary by a <see cref="Key"/>.</summary>
    public static readonly HashSet<string> Collections = new(StringComparer.Ordinal)
    {
        "System.Collections.Generic.List`1", "System.Collections.Generic.IList`1", "System.Collections.Generic.ICollection`1",
        "System.Collections.Generic.IEnumerable`1", "System.Collections.Generic.IReadOnlyList`1", "System.Collections.Generic.IReadOnlyCollection`1",
        "System.Collections.Generic.HashSet`1", "System.Collections.Generic.ISet`1", "System.Collections.Generic.Dictionary`2",
        "System.Collections.Generic.IDictionary`2", "System.Collections.Generic.IReadOnlyDictionary`2",
    };

    /// <summary>Levee's own records a contract may carry, judged by Levee's tests.</summary>
    public static readonly HashSet<string> LeveeRecords = new(StringComparer.Ordinal) { "Levee.ChangeSignal" };

    /// <summary>The System.Text.Json attributes a contract's member may carry: each says the same to the schema and the wire.</summary>
    public static readonly HashSet<string> MemberAttributes = new(StringComparer.Ordinal) { "JsonPropertyNameAttribute" };

    /// <summary>A dictionary key: a scalar the wire writes as a property name (Unit has none), or an enum.</summary>
    public static bool Key(string name) => name != "Levee.Unit" && Scalars.Contains(name);
}
