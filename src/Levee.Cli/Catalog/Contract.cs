using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Levee.Cli;

/// <summary>
/// A type as the published catalog names it: a scalar (<c>string</c>, <c>Guid</c>, <c>bytes</c>), a named type of the app's
/// (its full name, a nested one's under its holder's, <c>global::</c> in the global namespace), a <c>list&lt;T&gt;</c> or a
/// <c>map&lt;K, V&gt;</c>; <c>?</c> where the wire takes null.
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
        var name = Name(text, ref at);
        var arguments = Arguments(text, ref at);
        var written = Written(name, arguments);
        // A type nested in a generic one goes on after its holder's arguments (Outer<int>.Row): it's the app's, whatever its first name.
        var nested = false;
        for (var held = arguments; held.Count > 0 && at < text.Length && text[at] == '.';)
        {
            at++;
            var inner = Name(text, ref at);
            held = Arguments(text, ref at);
            written += "." + Written(inner, held);
            nested = true;
        }
        var nullable = at < text.Length && text[at] == '?';
        if (nullable)
        {
            at++;
        }
        return (name, arguments, nested) switch
        {
            ("list", [var item], false) => new ListRef(item, nullable),
            ("map", [var key, var value], false) => new MapRef(key, value, nullable),
            (_, [], false) when ScalarNames.Contains(name) => new ScalarRef(name, nullable),
            // An app's type always has a namespace (or global::), so it never reads as a scalar or a collection.
            _ when name.Contains('.', StringComparison.Ordinal) || name.StartsWith("global::", StringComparison.Ordinal) => new NamedRef(written, nullable),
            _ => throw new FormatException($"'{text}' isn't a type the catalog names: {name} is neither a scalar, list, map, nor a type with its namespace."),
        };
    }

    private static string Name(string text, ref int at)
    {
        var start = at;
        while (at < text.Length && text[at] is not ('<' or '>' or ',' or '?' or ' '))
        {
            at++;
        }
        return at > start ? text[start..at] : throw new FormatException($"'{text}' isn't a type the catalog names: a name is missing at {start}.");
    }

    private static List<TypeRef> Arguments(string text, ref int at)
    {
        List<TypeRef> arguments = [];
        if (at >= text.Length || text[at] != '<')
        {
            return arguments;
        }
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
        return arguments;
    }

    private static string Written(string name, List<TypeRef> arguments) => arguments.Count == 0 ? name : $"{name}<{string.Join(", ", arguments)}>";

    private static void Expect(string text, ref int at, char expected)
    {
        if (at >= text.Length || text[at] != expected)
        {
            throw new FormatException($"'{text}' isn't a type the catalog names: '{expected}' expected at {at}.");
        }
        at++;
    }

    private static readonly HashSet<string> ScalarNames = new(ContractLanguage.ScalarNames.Values.Append(ContractLanguage.BinaryName), StringComparer.Ordinal);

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
/// <param name="Retired">The wire names it retired (<c>[Retired]</c>), ordered; none when it retired none, so a catalog from before them reads the same.</param>
internal sealed record RecordShape(IReadOnlyList<MemberShape> Members, [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<string>? Retired = null) : TypeShape
{
    public bool Retires(string name) => Retired?.Contains(name, StringComparer.OrdinalIgnoreCase) == true;
}

/// <param name="Name">As the wire writes it: camel case, or its <c>[JsonPropertyName]</c>. Read whatever its case.</param>
/// <param name="Default">What the wire reads it as when it's left out; none when it's required, so leaving it out is refused.</param>
/// <param name="Description">Its own <c>[Description]</c>, or its wire name's term in its assembly's vocabulary; none when neither says one.</param>
/// <param name="Unit">
/// What its numbers are counted in, its <c>[Unit]</c>: the member's when it's a number, each item's when it's a list of them.
/// None when it says none, or its value object's type says it, so a catalog from before units reads the same.
/// </param>
/// <param name="Secret">It's marked <c>[Secret]</c>; written only where it is, so a catalog from before the marks reads the same.</param>
/// <param name="Personal">It's marked <c>[Personal]</c>, written as <paramref name="Secret"/> is.</param>
internal sealed record MemberShape(string Name, TypeRef Type, [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] WireValue? Default = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Description = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Unit = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool Secret = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool Personal = false)
{
    [JsonIgnore]
    public bool Required => Default is null;
}

/// <summary>A JSON value as the wire writes it, compared by its text: <c>null</c> is a value, a default that's null.</summary>
[JsonConverter(typeof(WireValueJson))]
internal sealed record WireValue(string Json)
{
    public override string ToString() => Json;

    private sealed class WireValueJson : JsonConverter<WireValue>
    {
        public override bool HandleNull => true;

        public override WireValue Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            using var value = JsonDocument.ParseValue(ref reader);
            return value.RootElement.ValueKind is JsonValueKind.Object or JsonValueKind.Array
                ? throw new JsonException("A default is one JSON value: a string, number, bool or null.")
                : new(value.RootElement.GetRawText());
        }

        public override void Write(Utf8JsonWriter writer, WireValue value, JsonSerializerOptions options) => writer.WriteRawValue(value.Json);
    }
}

/// <param name="Values">Each as the wire writes it, by name.</param>
internal sealed record EnumShape(IReadOnlyList<string> Values) : TypeShape;

/// <summary>An abstract record of shapes, each case named by its <c>$type</c>.</summary>
internal sealed record ChoiceShape(IReadOnlyList<ChoiceCase> Cases) : TypeShape;

/// <param name="Type">A record of the app's, never null: a case is a subtype, so nothing else is one, and one subtype is one name.</param>
internal sealed record ChoiceCase(Discriminator Discriminator, [property: JsonConverter(typeof(CaseTypeJson))] NamedRef Type);

/// <summary>A choice case's type as the catalog names it: what isn't one of the app's types, or is one that may be null, is no catalog this command wrote.</summary>
internal sealed class CaseTypeJson : JsonConverter<NamedRef>
{
    public override NamedRef Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        var text = reader.TokenType == JsonTokenType.String ? reader.GetString()! : throw new JsonException("A choice's case is a type's name, like App.Circle.");
        try
        {
            return TypeRef.Parse(text) is NamedRef { Nullable: false } named
                ? named
                : throw new JsonException($"A choice's case is one of the app's records, never null, and {text} isn't.");
        }
        catch (FormatException e)
        {
            throw new JsonException(e.Message, e);
        }
    }

    public override void Write(Utf8JsonWriter writer, NamedRef value, JsonSerializerOptions options) => writer.WriteStringValue(value.ToString());
}

/// <summary>A value object: the one scalar its converter writes, and what it promises of it.</summary>
/// <param name="Wire">A scalar, never null: a value object is the language's own scalar, so nothing else is one's wire.</param>
/// <param name="Unit">What a numeric one is counted in, its type's <c>[Unit]</c>, read wherever it's carried; none when it says none, so a catalog from before reads the same.</param>
internal sealed record ValueShape([property: JsonConverter(typeof(ScalarWireJson))] ScalarRef Wire, string? Format, string? Pattern,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Unit = null) : TypeShape;

/// <summary>A value object's wire as the catalog names it: what isn't a scalar is no catalog this command wrote.</summary>
internal sealed class ScalarWireJson : JsonConverter<ScalarRef>
{
    /// <summary>The catalog's names for what a value object may write (<see cref="ContractLanguage.ValueWires"/>), the generator's set.</summary>
    internal static readonly HashSet<string> Names = new(ContractLanguage.ValueWires.Select(w => ContractLanguage.ScalarNames[w]), StringComparer.Ordinal);

    public override ScalarRef Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        var text = reader.TokenType == JsonTokenType.String ? reader.GetString()! : throw new JsonException("A value object's wire is a string, like string or Guid.");
        try
        {
            return TypeRef.Parse(text) is ScalarRef { Nullable: false } scalar && Names.Contains(scalar.Name)
                ? scalar
                : throw new JsonException($"A value object's wire is one scalar a schema names, never null, and {text} isn't.");
        }
        catch (FormatException e)
        {
            throw new JsonException(e.Message, e);
        }
    }

    public override void Write(Utf8JsonWriter writer, ScalarRef value, JsonSerializerOptions options) => writer.WriteStringValue(value.ToString());
}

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

/// <summary>Whose rows an operation sees: its input's scope, its caller's, none, every tenant's, or its caller's parent's own.</summary>
internal enum OperationScope
{
    Input,
    Caller,
    Unscoped,
    Platform,
    Parent,
}

/// <summary>
/// The names the catalog writes Levee's enums by: an effect's, joined by <c>|</c> in the order Levee declares them
/// (<c>read|write</c>), and any other enum's camel cased, as the wire writes it.
/// </summary>
internal static class CatalogNames
{
    private static readonly (Effects Flag, string Name)[] EffectNames = [(Effects.Read, "read"), (Effects.Write, "write"), (Effects.External, "external")];

    private const Effects Declared = Effects.Read | Effects.Write | Effects.External;

    public static string Of(Effects effects) =>
        (effects & ~Declared) == 0
            ? string.Join("|", EffectNames.Where(e => effects.HasFlag(e.Flag)).Select(e => e.Name))
            : throw new ArgumentOutOfRangeException(nameof(effects), effects, "Levee declares no such effect.");

    public static string Of<TEnum>(TEnum value)
        where TEnum : struct, Enum =>
        Enum.IsDefined(value)
            ? JsonNamingPolicy.CamelCase.ConvertName(value.ToString())
            : throw new ArgumentOutOfRangeException(nameof(value), value, $"{typeof(TEnum).Name} declares no such value.");

    /// <summary>Effects as the catalog writes them; a name Levee doesn't declare is no catalog's.</summary>
    internal sealed class EffectsJson : JsonConverter<Effects>
    {
        public override Effects Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            var written = reader.TokenType == JsonTokenType.String ? reader.GetString()! : throw new JsonException("Effects are a string, like read|write.");
            var effects = Effects.None;
            foreach (var name in written.Length == 0 ? [] : written.Split('|'))
            {
                effects |= EffectNames.FirstOrDefault(e => e.Name == name) is { Name: not null } known
                    ? known.Flag
                    : throw new JsonException($"'{name}' isn't an effect: read, write and external are.");
            }
            return Of(effects) == written ? effects : throw new JsonException($"'{written}' isn't how the catalog writes {Of(effects)}.");
        }

        public override void Write(Utf8JsonWriter writer, Effects value, JsonSerializerOptions options) => writer.WriteStringValue(Of(value));
    }
}

/// <summary>What the generator writes into the build for each operation (<c>LeveeContractAttribute</c>).</summary>
internal sealed record ContractView(string Input, TypeRef Result, bool Replayable, IReadOnlyDictionary<string, TypeShape> Types);

/// <summary>What the generator writes into the build for each product event the app declares (<c>LeveeEventAttribute</c>).</summary>
internal sealed record EventContractView(string Type, IReadOnlyDictionary<string, TypeShape> Types);

/// <summary>What the generator wrote of a process: its input's type, each step's name and result, and every type they reach.</summary>
internal sealed record ProcessContractView(TypeRef Input, IReadOnlyList<CatalogCommand.StepView> Steps, IReadOnlyDictionary<string, TypeShape> Types);

/// <summary>
/// What an operation's product events are called where it isn't its catalog name (<c>[ProductEvent]</c> on it): another
/// name, or none at all (<see cref="Name"/> null, <c>Ignore = true</c>), written <c>null</c>. Downstream reports are keyed by it.
/// </summary>
[JsonConverter(typeof(OperationEventJson))]
internal sealed record OperationEvent(string? Name)
{
    /// <summary>No event at all: the operation is <c>[ProductEvent(Ignore = true)]</c>.</summary>
    public static OperationEvent None { get; } = new((string?)null);

    private sealed class OperationEventJson : JsonConverter<OperationEvent>
    {
        public override bool HandleNull => true;

        public override OperationEvent Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) => reader.TokenType switch
        {
            JsonTokenType.Null => None,
            JsonTokenType.String when reader.GetString() is { } name && !string.IsNullOrWhiteSpace(name) => new(name),
            _ => throw new JsonException("An operation's event is the name it goes by, never empty, or null when it's no event."),
        };

        public override void Write(Utf8JsonWriter writer, OperationEvent value, JsonSerializerOptions options)
        {
            if (value.Name is null)
            {
                writer.WriteNullValue();
            }
            else
            {
                writer.WriteStringValue(value.Name);
            }
        }
    }
}

/// <summary>
/// The published catalog, <c>catalog.json</c> beside the project it's the catalog of: what <c>dotnet levee catalog --json</c>
/// prints, committed, so a change to it is reviewed as a diff. Written the one way, so the same catalog is the same text:
/// the list of its operations, or, once the app declares product events, an object of its operations and its events, so a
/// catalog with none reads as it always has.
/// </summary>
internal static class CatalogFile
{
    public const string Name = "catalog.json";

    /// <summary>The wire's own strictness, so a file edited by hand into something else is refused, indented for its diffs.</summary>
    private static readonly JsonSerializerOptions Options = Indented();

    private static JsonSerializerOptions Indented()
    {
        // Its line breaks are the writer's, one way on every machine; a string's own (a default holding U+2028) stay as they are.
        var options = new JsonSerializerOptions(LeveeJson.Options) { WriteIndented = true, NewLine = "\n" };
        options.MakeReadOnly();
        return options;
    }

    public static string Beside(string project) => Path.Combine(Path.GetDirectoryName(Path.GetFullPath(project))!, Name);

    public static string Serialize(CatalogCommand.CatalogView catalog) => JsonSerializer.Serialize(catalog, Options) + "\n";

    /// <summary>One entry as the file writes it: what two catalogs' entries are compared by, since a record holding a list isn't equal by value.</summary>
    public static string Text<T>(T? entry) where T : class => entry is null ? "" : JsonSerializer.Serialize(entry, Options);

    public static void Write(string path, CatalogCommand.CatalogView catalog) =>
        File.WriteAllText(path, Serialize(catalog), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

    /// <summary>A catalog read back, every type it names described: one that isn't is no catalog this command wrote.</summary>
    public static CatalogCommand.CatalogView Parse(string text, string source)
    {
        CatalogCommand.CatalogView? catalog;
        try
        {
            catalog = JsonSerializer.Deserialize<CatalogCommand.CatalogView>(text, Options);
        }
        catch (JsonException e)
        {
            throw Unwritten(source, e.Path is { } at && !e.Message.Contains(at, StringComparison.Ordinal) ? $"{e.Message} at {at}" : e.Message);
        }
        if (catalog is null)
        {
            throw Unwritten(source, "it's null");
        }
        // The wire holds a member's nullability, not a list's items or a map's values: those are checked here.
        if (Null(catalog) is { } hole)
        {
            throw Unwritten(source, hole);
        }
        if (catalog.Tested is { } tested && (tested.Operations is null || tested.Vendors is null
            || tested.Operations.Any(o => o.Value?.Codes is null || o.Value.Codes.Any(c => c is null) || o.Value.Codes.Distinct(StringComparer.Ordinal).Count() != o.Value.Codes.Count)
            || tested.Vendors.Any(v => v.Value is null || v.Value.Distinct().Count() != v.Value.Count)))
        {
            throw Unwritten(source, "what it says is tested holds a null, or a code or a status twice");
        }
        if (catalog.Operations.GroupBy(o => o.Name, StringComparer.Ordinal).FirstOrDefault(g => g.Count() > 1) is { } twice)
        {
            throw Unwritten(source, $"{twice.Key} is in it twice");
        }
        if (catalog.Access.Select(a => AccessLines.Unfit(a.Key, a.Value) is { } why ? $"the access word '{a.Key}': {why}" : null).FirstOrDefault(p => p is not null) is { } unfit)
        {
            throw Unwritten(source, unfit);
        }
        if (catalog.Access.Keys.FirstOrDefault(w => !catalog.Operations.Any(o => o.Access == w)) is { } undeclared)
        {
            throw Unwritten(source, $"it describes the access word '{undeclared}', which none of its operations declares");
        }
        if (catalog.Events.GroupBy(e => e.Name, StringComparer.Ordinal).FirstOrDefault(g => g.Count() > 1) is { } eventTwice)
        {
            throw Unwritten(source, $"the event {eventTwice.Key} is in it twice");
        }
        if (catalog.Processes.GroupBy(p => p.Name, StringComparer.Ordinal).FirstOrDefault(g => g.Count() > 1) is { } processTwice)
        {
            throw Unwritten(source, $"the process {processTwice.Key} is in it twice");
        }
        if (catalog.Meters.Any(m => m is null || !MeterNames.IsName(m.Name) || !MeterNames.IsUnit(m.Unit)))
        {
            throw Unwritten(source, "a meter in it is null, or isn't named or united as a [Meter] is");
        }
        if (catalog.Meters.GroupBy(m => m.Name, StringComparer.Ordinal).FirstOrDefault(g => g.Count() > 1) is { } meterTwice)
        {
            throw Unwritten(source, $"the meter {meterTwice.Key} is in it twice");
        }
        var contracts = Contracts(catalog).ToList();
        if (contracts.Select(Twice).FirstOrDefault(t => t is not null) is { } named)
        {
            throw Unwritten(source, named);
        }
        foreach (var contract in contracts)
        {
            if (Undescribed(contract) is { } missing)
            {
                throw Unwritten(source, $"{contract.Label} names {missing}, which its types don't describe");
            }
            if (Miscounted(contract) is { } miscounted)
            {
                throw Unwritten(source, miscounted);
            }
            foreach (var @case in contract.Types.Values.OfType<ChoiceShape>().SelectMany(c => c.Cases))
            {
                var problem = contract.Types.TryGetValue(@case.Type.Name, out var shape)
                    ? ContractLanguage.CaseProblem(@case.Type.Name, Kind(shape))
                    : $"names {@case.Type.Name} as a case, which its types don't describe";
                if (problem is not null)
                {
                    throw Unwritten(source, $"{contract.Label}'s choice {problem}");
                }
            }
        }
        // A product event is a record of its members (LEVEE119), which the audit writes as an object.
        if (catalog.Events.FirstOrDefault(e => e.Types[e.Type] is not RecordShape) is { } unrecorded)
        {
            throw Unwritten(source, $"the event {unrecorded.Name}'s type {unrecorded.Type} isn't a record");
        }
        return catalog;
    }

    /// <summary>One place the catalog describes types: an operation, from its input and its result; an event, from its record.</summary>
    private sealed record Contract(string Label, IReadOnlyDictionary<string, TypeShape> Types, IReadOnlyList<TypeRef> Roots);

    private static IEnumerable<Contract> Contracts(CatalogCommand.CatalogView catalog) =>
        catalog.Operations.Select(o => new Contract(o.Name, o.Types, [new NamedRef(o.Type, false), o.Result]))
            .Concat(catalog.Events.Select(e => new Contract($"the event {e.Name}", e.Types, [new NamedRef(e.Type, false)])))
            .Concat(catalog.Processes.Select(p => new Contract($"the process {p.Name}", p.Types, [p.Input, .. p.Steps.Select(s => s.Result)])));

    /// <summary>
    /// Where a type names two of its parts as the wire reads one, which the contract language refuses, so no build writes it,
    /// or null: a record's members or an enum's values whatever their case, a choice's cases by their discriminator or by
    /// the type each is.
    /// </summary>
    private static string? Twice(Contract contract)
    {
        static string? Repeated<T>(IEnumerable<T> parts, IEqualityComparer<T> same) =>
            parts.GroupBy(p => p, same).FirstOrDefault(g => g.Count() > 1) is { } twice
                ? string.Join(" and ", twice.Select(p => p!.ToString()).Distinct(StringComparer.Ordinal))
                : null;
        foreach (var (name, shape) in contract.Types)
        {
            var repeated = shape switch
            {
                RecordShape record => Repeated(record.Members.Select(m => m.Name), StringComparer.OrdinalIgnoreCase),
                EnumShape values => Repeated(values.Values, StringComparer.OrdinalIgnoreCase),
                ChoiceShape choice => Repeated(choice.Cases.Select(c => c.Discriminator), EqualityComparer<Discriminator>.Default)
                    ?? Repeated(choice.Cases.Select(c => c.Type.ToString()), StringComparer.Ordinal),
                _ => null,
            };
            if (repeated is not null)
            {
                return $"{contract.Label}: its type {name} names {repeated} twice";
            }
            if (shape is RecordShape { Retired: { } retired } kept)
            {
                if (Repeated(retired, StringComparer.OrdinalIgnoreCase) is { } twice)
                {
                    return $"{contract.Label}: its type {name} retires {twice} twice";
                }
                if (kept.Members.FirstOrDefault(m => kept.Retires(m.Name)) is { } reused)
                {
                    return $"{contract.Label}: its type {name} has a member under {reused.Name}, a name it retired";
                }
            }
        }
        return null;
    }

    /// <summary>
    /// Where a member says its numbers are counted in one unit and their value object's type in another, which LEVEE104
    /// refuses, so no build writes it, or null: read, the diff would take the member's and miss what a reader of the type read.
    /// </summary>
    private static string? Miscounted(Contract contract)
    {
        foreach (var (name, shape) in contract.Types)
        {
            foreach (var member in (shape as RecordShape)?.Members ?? [])
            {
                var counted = member.Type is ListRef list ? list.Item : member.Type;
                if (member.Unit is { } said && counted is NamedRef named && contract.Types[named.Name] is ValueShape { Unit: { } own } && own != said)
                {
                    return $"{contract.Label}: its type {name}'s member {member.Name} is counted in {said}, and its type {named.Name} in {own}";
                }
            }
        }
        return null;
    }

    /// <summary>Where the catalog holds null in a list or a map, which nothing it writes does, or null.</summary>
    private static string? Null(CatalogCommand.CatalogView catalog)
    {
        IReadOnlyList<CatalogCommand.OperationView?> operations = catalog.Operations;
        IReadOnlyList<CatalogCommand.EventView?> events = catalog.Events;
        if (operations.Any(o => o is null))
        {
            return "an operation is null";
        }
        if (events.Any(e => e is null))
        {
            return "an event is null";
        }
        foreach (var operation in catalog.Operations)
        {
            var hole = operation.Errors.Any(e => e is null) ? "its errors hold null"
                : operation.Refusals.Any(r => r is null) ? "its refusals hold null"
                : Null(operation.Types);
            if (hole is not null)
            {
                return $"{operation.Name}: {hole}";
            }
        }
        IReadOnlyList<CatalogCommand.ProcessView?> processes = catalog.Processes;
        if (processes.Any(p => p is null))
        {
            return "a process is null";
        }
        if (catalog.Processes.FirstOrDefault(p => p.Steps is null || p.Steps.Any(s => s is null)) is { } stepless)
        {
            return $"the process {stepless.Name}: its steps hold null";
        }
        return catalog.Events.Select(e => Null(e.Types) is { } hole ? $"the event {e.Name}: {hole}" : null)
            .Concat(catalog.Processes.Select(p => Null(p.Types) is { } hole ? $"the process {p.Name}: {hole}" : null))
            .FirstOrDefault(h => h is not null);
    }

    private static string? Null(IReadOnlyDictionary<string, TypeShape> types) =>
        types.FirstOrDefault(t => t.Value is null) is { Key: { } empty } ? $"its type {empty} is null"
        : types.FirstOrDefault(t => t.Value switch
            {
                RecordShape record => record.Members.Any(m => m is null) || record.Retired?.Any(r => r is null) == true,
                EnumShape values => values.Values.Any(v => v is null),
                ChoiceShape choice => choice.Cases.Any(c => c is null),
                _ => false,
            }) is { Key: { } holding } ? $"its type {holding} holds null"
        : null;

    private static CliException Unwritten(string source, string why) =>
        new($"{source} isn't a catalog dotnet levee catalog writes ({why}). Fix: write it again, dotnet levee catalog --write, and review the change.");

    /// <summary>The first named type the contract reaches that its types don't describe, or null.</summary>
    private static string? Undescribed(Contract contract)
    {
        var pending = new Stack<TypeRef>(contract.Roots);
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
                    if (!contract.Types.TryGetValue(named.Name, out var shape))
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

    private static ContractLanguage.Shape Kind(TypeShape shape) => shape switch
    {
        RecordShape => ContractLanguage.Shape.Record,
        ChoiceShape => ContractLanguage.Shape.Choice,
        EnumShape => ContractLanguage.Shape.Enum,
        ValueShape => ContractLanguage.Shape.Value,
        _ => throw new InvalidOperationException($"{shape.GetType().Name} isn't a shape the catalog describes."),
    };

    private static IEnumerable<TypeRef> Reached(TypeShape shape) => shape switch
    {
        RecordShape record => record.Members.Select(m => m.Type),
        ChoiceShape choice => choice.Cases.Select(c => c.Type),
        ValueShape value => [value.Wire],
        _ => [],
    };
}
