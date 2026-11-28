using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Levee.Cli;

/// <summary>
/// A type as the published catalog names it: a scalar (<c>string</c>, <c>Guid</c>), a named type of the app's (its full name,
/// <c>global::</c> in the global namespace), a <c>list&lt;T&gt;</c> or a <c>map&lt;K, V&gt;</c>; <c>?</c> where the wire takes null.
/// </summary>
[JsonConverter(typeof(TypeRefJson))]
internal abstract record TypeRef(bool Nullable)
{
    public sealed override string ToString()
    {
        var core = this switch
        {
            ScalarRef s => s.Name,
            NamedRef n => n.Name,
            ListRef l => $"list<{l.Item}>",
            MapRef m => $"map<{m.Key}, {m.Value}>",
            _ => throw new InvalidOperationException($"{GetType().Name} isn't a type the catalog names."),
        };
        return Nullable ? core + "?" : core;
    }

    /// <exception cref="FormatException">The text isn't one.</exception>
    public static TypeRef Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var at = 0;
        var parsed = Read(text, ref at);
        return at == text.Length ? parsed : throw new FormatException($"'{text}' isn't a type the catalog names: '{text[at..]}' is left over.");
    }

    private static TypeRef Read(string text, ref int at)
    {
        var start = at;
        while (at < text.Length && text[at] is not ('<' or '>' or ',' or '?' or ' '))
        {
            at++;
        }
        var name = text[start..at];
        if (name.Length == 0)
        {
            throw new FormatException($"'{text}' isn't a type the catalog names: a name is missing at {start}.");
        }
        List<TypeRef> arguments = [];
        if (at < text.Length && text[at] == '<')
        {
            do
            {
                at++;
                if (arguments.Count > 0)
                {
                    Expect(text, ref at, ' ');
                }
                arguments.Add(Read(text, ref at));
            }
            while (at < text.Length && text[at] == ',');
            Expect(text, ref at, '>');
        }
        var nullable = at < text.Length && text[at] == '?';
        if (nullable)
        {
            at++;
        }
        return (name, arguments) switch
        {
            ("list", [var item]) => new ListRef(item, nullable),
            ("map", [var key, var value]) => new MapRef(key, value, nullable),
            (_, []) when ScalarNames.Contains(name) => new ScalarRef(name, nullable),
            // An app's type always has a namespace (or global::), so it never reads as a scalar or a collection.
            _ when name.Contains('.', StringComparison.Ordinal) || name.StartsWith("global::", StringComparison.Ordinal) =>
                new NamedRef(arguments.Count == 0 ? name : $"{name}<{string.Join(", ", arguments)}>", nullable),
            _ => throw new FormatException($"'{text}' isn't a type the catalog names: {name} is neither a scalar, list, map, nor a type with its namespace."),
        };
    }

    private static void Expect(string text, ref int at, char expected)
    {
        if (at >= text.Length || text[at] != expected)
        {
            throw new FormatException($"'{text}' isn't a type the catalog names: '{expected}' expected at {at}.");
        }
        at++;
    }

    private static readonly HashSet<string> ScalarNames = new(ContractLanguage.ScalarNames.Values, StringComparer.Ordinal);

    private sealed class TypeRefJson : JsonConverter<TypeRef>
    {
        public override TypeRef Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            try
            {
                return Parse(reader.GetString() ?? throw new JsonException("A type is a string."));
            }
            catch (FormatException e)
            {
                throw new JsonException(e.Message, e);
            }
        }

        public override void Write(Utf8JsonWriter writer, TypeRef value, JsonSerializerOptions options) => writer.WriteStringValue(value.ToString());
    }
}

internal sealed record ScalarRef(string Name, bool Nullable) : TypeRef(Nullable);

/// <summary>A type of the app's (a record, a choice, an enum, a value object), described once in its operation's <c>types</c>.</summary>
internal sealed record NamedRef(string Name, bool Nullable) : TypeRef(Nullable);

internal sealed record ListRef(TypeRef Item, bool Nullable) : TypeRef(Nullable);

internal sealed record MapRef(TypeRef Key, TypeRef Value, bool Nullable) : TypeRef(Nullable);

/// <summary>What a named type is on the wire.</summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "kind")]
[JsonDerivedType(typeof(RecordShape), "record")]
[JsonDerivedType(typeof(EnumShape), "enum")]
[JsonDerivedType(typeof(ChoiceShape), "choice")]
[JsonDerivedType(typeof(ValueShape), "value")]
internal abstract record TypeShape;

/// <summary>A plain positional record: its members are its parameters, in their order.</summary>
internal sealed record RecordShape(IReadOnlyList<MemberShape> Members) : TypeShape;

/// <param name="Name">As the wire writes it: camel case, or its <c>[JsonPropertyName]</c>. Read whatever its case.</param>
/// <param name="Required">It has no default, so a caller that leaves it out is refused.</param>
internal sealed record MemberShape(string Name, TypeRef Type, bool Required);

/// <param name="Values">Each as the wire writes it, by name.</param>
internal sealed record EnumShape(IReadOnlyList<string> Values) : TypeShape;

/// <summary>An abstract record of shapes, each case named by its <c>$type</c>.</summary>
internal sealed record ChoiceShape(IReadOnlyList<ChoiceCase> Cases) : TypeShape;

internal sealed record ChoiceCase(Discriminator Discriminator, TypeRef Type);

/// <summary>A value object: the one scalar its converter writes, and what it promises of it.</summary>
internal sealed record ValueShape(TypeRef Wire, string? Format, string? Pattern) : TypeShape;

/// <summary>A choice's <c>$type</c>, which <c>[JsonDerivedType]</c> makes a string or a number: <c>"1"</c> and <c>1</c> are two.</summary>
[JsonConverter(typeof(DiscriminatorJson))]
internal readonly record struct Discriminator(string? Name, int? Number)
{
    public override string ToString() => Name ?? Number?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "";

    private sealed class DiscriminatorJson : JsonConverter<Discriminator>
    {
        public override Discriminator Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) => reader.TokenType switch
        {
            JsonTokenType.String => new(reader.GetString(), null),
            JsonTokenType.Number => new(null, reader.GetInt32()),
            _ => throw new JsonException("A discriminator is a string or a number."),
        };

        public override void Write(Utf8JsonWriter writer, Discriminator value, JsonSerializerOptions options)
        {
            if (value.Number is { } number)
            {
                writer.WriteNumberValue(number);
            }
            else
            {
                writer.WriteStringValue(value.Name);
            }
        }
    }
}

/// <summary>What the generator writes into the build for each operation (<c>LeveeContractAttribute</c>).</summary>
internal sealed record ContractView(string Input, TypeRef Result, IReadOnlyDictionary<string, TypeShape> Types);

/// <summary>
/// The published catalog, <c>catalog.json</c> beside the project it's the catalog of: what <c>dotnet levee catalog --json</c>
/// prints, committed, so a change to it is reviewed as a diff. Written the one way, so the same catalog is the same text.
/// </summary>
internal static class CatalogFile
{
    public const string Name = "catalog.json";

    /// <summary>The wire's own strictness, so a file edited by hand into something else is refused, indented for its diffs.</summary>
    private static readonly JsonSerializerOptions Options = Indented();

    private static JsonSerializerOptions Indented()
    {
        var options = new JsonSerializerOptions(LeveeJson.Options) { WriteIndented = true };
        options.MakeReadOnly();
        return options;
    }

    public static string Beside(string project) => Path.Combine(Path.GetDirectoryName(Path.GetFullPath(project))!, Name);

    public static string Serialize(IReadOnlyList<CatalogCommand.OperationView> operations) =>
        JsonSerializer.Serialize(operations, Options).ReplaceLineEndings("\n") + "\n";

    public static void Write(string path, IReadOnlyList<CatalogCommand.OperationView> operations) =>
        File.WriteAllText(path, Serialize(operations), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

    /// <summary>A catalog read back, every type it names described: one that isn't is no catalog this command wrote.</summary>
    public static IReadOnlyList<CatalogCommand.OperationView> Parse(string text, string source)
    {
        IReadOnlyList<CatalogCommand.OperationView>? operations;
        try
        {
            operations = JsonSerializer.Deserialize<IReadOnlyList<CatalogCommand.OperationView>>(text, Options);
        }
        catch (JsonException e)
        {
            throw Unwritten(source, e.Message);
        }
        if (operations is null)
        {
            throw Unwritten(source, "it's null");
        }
        if (operations.GroupBy(o => o.Name, StringComparer.Ordinal).FirstOrDefault(g => g.Count() > 1) is { } twice)
        {
            throw Unwritten(source, $"{twice.Key} is in it twice");
        }
        foreach (var operation in operations)
        {
            if (Undescribed(operation) is { } missing)
            {
                throw Unwritten(source, $"{operation.Name} names {missing}, which its types don't describe");
            }
        }
        return operations;
    }

    private static CliException Unwritten(string source, string why) =>
        new($"{source} isn't a catalog dotnet levee catalog writes ({why}). Fix: write it again, dotnet levee catalog --write, and review the change.");

    /// <summary>The first named type the operation reaches that its types don't describe, or null.</summary>
    private static string? Undescribed(CatalogCommand.OperationView operation)
    {
        var pending = new Stack<TypeRef>([new NamedRef(operation.Type, false), operation.Result]);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        while (pending.TryPop(out var type))
        {
            switch (type)
            {
                case ListRef list:
                    pending.Push(list.Item);
                    break;
                case MapRef map:
                    pending.Push(map.Key);
                    pending.Push(map.Value);
                    break;
                case NamedRef named when seen.Add(named.Name):
                    if (!operation.Types.TryGetValue(named.Name, out var shape))
                    {
                        return named.Name;
                    }
                    foreach (var reached in Reached(shape))
                    {
                        pending.Push(reached);
                    }
                    break;
            }
        }
        return null;
    }

    internal static IEnumerable<TypeRef> Reached(TypeShape shape) => shape switch
    {
        RecordShape record => record.Members.Select(m => m.Type),
        ChoiceShape choice => choice.Cases.Select(c => c.Type),
        ValueShape value => [value.Wire],
        _ => [],
    };
}
