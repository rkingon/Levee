namespace Levee;

/// <summary>
/// The contract language's types, by metadata name: one definition, compiled into both LEVEE104 and the catalog's check at
/// start, so what the build allows and what a host starts with can't drift apart. A name here is the framework's type by its
/// full metadata name (a nested type's holder in it, <c>System.Partner+Guid</c>), from an assembly no app built: a type of the
/// app's that shares a framework name is the app's own, whatever it's called.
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

    /// <summary>
    /// What a value object's <c>[ValueObject(typeof(...))]</c> may say it writes, by metadata name: a scalar whose JSON a
    /// schema names (a string, a number, a bool, a Guid, a date or time, a URI). <c>Unit</c> is no value, and a
    /// <c>Version</c>'s string has no schema of its own. The generator, the start check and the catalog's parse read this one set.
    /// </summary>
    public static readonly HashSet<string> ValueWires = new(Scalars.Where(s => s is not ("Levee.Unit" or "System.Version")), StringComparer.Ordinal);

    /// <summary>Collections the wire builds back as it writes them: one dimension, and a dictionary by a <see cref="Key"/>.</summary>
    public static readonly HashSet<string> Collections = new(StringComparer.Ordinal)
    {
        "System.Collections.Generic.List`1", "System.Collections.Generic.IList`1", "System.Collections.Generic.ICollection`1",
        "System.Collections.Generic.IEnumerable`1", "System.Collections.Generic.IReadOnlyList`1", "System.Collections.Generic.IReadOnlyCollection`1",
        "System.Collections.Generic.HashSet`1", "System.Collections.Generic.ISet`1", "System.Collections.Generic.Dictionary`2",
        "System.Collections.Generic.IDictionary`2", "System.Collections.Generic.IReadOnlyDictionary`2",
    };

    /// <summary>Levee's own records a contract may carry, judged by Levee's tests.</summary>
    public static readonly HashSet<string> LeveeRecords = new(StringComparer.Ordinal) { "Levee.ChangeSignal", "Levee.OAuthConsentRequest", "Levee.OAuthConsentCallback" };

    /// <summary>The System.Text.Json attributes a contract's member may carry: each says the same to the schema and the wire.</summary>
    public static readonly HashSet<string> MemberAttributes = new(StringComparer.Ordinal) { "JsonPropertyNameAttribute" };

    /// <summary>A dictionary key: a scalar the wire writes as a property name (Unit has none), or an enum.</summary>
    public static bool Key(string name) => name != "Levee.Unit" && Scalars.Contains(name);

    /// <summary>What a type of the app's in a contract is, as the catalog describes it.</summary>
    public enum Shape
    {
        Record,
        Choice,
        Enum,
        Value,
    }

    /// <summary>
    /// Why a choice's case isn't one, or null. A case is a plain positional record: the wire writes it as an object carrying its
    /// <c>$type</c>, which a value object (one scalar), an enum or another choice has nowhere to carry. The generator, the start
    /// check and the catalog's parse each hand this the shape they see, so a build can't publish a catalog its own parse refuses.
    /// </summary>
    public static string? CaseProblem(string name, Shape shape) => shape switch
    {
        Shape.Record => null,
        Shape.Value => $"names {name} as a case, which is a value object: the wire writes a case as an object carrying its $type, and a value "
            + "object is one scalar. Fix: make the case a plain positional record holding the value, record <YourCase>(<YourValue> Value)",
        Shape.Enum => $"names {name} as a case, which is an enum. Fix: make the case a plain positional record",
        _ => $"names {name} as a case, which is itself a choice. Fix: name each of its records as a case of this one",
    };

    /// <summary>
    /// Why an enum isn't one the wire writes as the catalog shows it, or null. A contract's enum is its members' names and
    /// nothing else: the wire writes each by its own name camel cased (<paramref name="members"/>' <c>Wire</c>) and reads one
    /// name back whatever its case, so every value a caller sends or reads is one the catalog lists.
    /// </summary>
    /// <param name="flags">Whether the enum is <c>[Flags]</c>.</param>
    /// <param name="attribute">A System.Text.Json attribute on the enum or one of its members, by name, or null.</param>
    /// <param name="members">Each member's name, its value, and its name as the wire writes it.</param>
    public static string? EnumProblem(bool flags, string? attribute, IReadOnlyList<(string Name, object? Value, string Wire)> members)
    {
        if (flags)
        {
            return "is [Flags]: the wire would write a combination of its members as their names joined by commas, which no catalog shows and no "
                + "caller can name. Fix: a set of them is a list of a plain enum, List<<YourEnum>>";
        }
        if (attribute is not null)
        {
            return $"carries [{attribute.Replace("Attribute", "")}], which writes it apart from its members' own names, the only names the catalog shows. "
                + "Fix: take it off, and name each member as the wire should read it (camel cased)";
        }
        if (members.GroupBy(m => m.Value).FirstOrDefault(g => g.Count() > 1) is { } alias)
        {
            return $"names {string.Join(" and ", alias.Select(m => m.Name))} the one value, which the wire writes by one name, so what a caller means by the "
                + "other is lost. Fix: give each member a value of its own; a name kept for an old one is a member of its own, mapped in the handler";
        }
        return members.GroupBy(m => m.Wire, StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1) is { } same
            ? $"writes {string.Join(" and ", same.Select(m => m.Name))} by one name, {same.Key}, which the wire reads whatever its case, so it reads both as "
                + "the first. Fix: rename one"
            : null;
    }

    /// <summary>
    /// Why the names a type retired (<c>[Retired]</c>) aren't ones it can keep, or null: a choice has none of its own to retire,
    /// a blank name is none, and a member written under one would read what was written with the member it retired as itself.
    /// The generator and the start check each hand this what they see, so the two can't judge a record apart.
    /// </summary>
    /// <param name="choice">Whether the type is a choice of shapes, whose members are its cases'.</param>
    /// <param name="retired">Each <c>[Retired]</c>'s name as written, null included.</param>
    /// <param name="members">Each member's name and its name as the wire writes it.</param>
    public static string? RetiredProblem(bool choice, IReadOnlyList<string?> retired, IReadOnlyList<(string Name, string Wire)> members)
    {
        if (retired.Count == 0)
        {
            return null;
        }
        if (choice)
        {
            return "retires a name, but a choice's cases own the members. Fix: retire the name on the record of the case that had it, " + Retirement("<your-old-name>");
        }
        if (retired.Any(string.IsNullOrWhiteSpace))
        {
            return "retires a blank name, which no member was written under. Fix: name the wire name the removed member had, " + Retirement("<your-old-name>");
        }
        foreach (var name in retired)
        {
            if (members.FirstOrDefault(m => string.Equals(m.Wire, name, StringComparison.OrdinalIgnoreCase)) is { Name: not null } reused)
            {
                return $"writes {reused.Name} under {reused.Wire}, a name it retired ({Retirement(name!)}), so what was written with the member it retired "
                    + $"(a job queued, an answer a key or a step kept, a client not yet upgraded) is read as {reused.Name}. Fix: give {reused.Name} a name "
                    + "of its own; a retired name stays retired";
            }
        }
        return null;
    }

    /// <summary>The attribute retiring <paramref name="name"/>, as C# writes it, so a fix that prints it compiles whatever the name holds.</summary>
    public static string Retirement(string name)
    {
        var literal = new System.Text.StringBuilder("[Retired(\"");
        foreach (var c in name)
        {
            literal.Append(c switch
            {
                '"' => "\\\"",
                '\\' => "\\\\",
                '\n' => "\\n",
                '\r' => "\\r",
                '\t' => "\\t",
                // What a regular literal can't hold as itself: a control character, a line break C# reads as one, half a surrogate pair.
                _ when c < ' ' || c is '\u0085' or '\u2028' or '\u2029' || char.IsSurrogate(c) => $"\\u{(int)c:x4}",
                _ => c.ToString(),
            });
        }
        return literal.Append("\")]").ToString();
    }
}
