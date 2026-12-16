using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Schema;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace Levee;

/// <summary>
/// The wire format. Strict on what's sent (unknown members and missing required parameters are refused), and, on what's
/// answered, tolerant of a member a caller doesn't know yet.
/// </summary>
public static class LeveeJson
{
    /// <summary>
    /// The contract wire: strict (unknown members refused, nullability and required parameters respected, every member
    /// written, numbers as numbers), enums by name, and a value's own JSON its value object's. Nothing configures it: every
    /// schema Levee shows is this wire's, so a setting changed would make each of them a promise the wire breaks. What's
    /// answered is read with <see cref="Answers"/>, this wire but for a member its reader doesn't know.
    /// </summary>
    public static JsonSerializerOptions Options { get; } = Create();

    /// <summary>
    /// The contract wire as a caller reads what it's answered (a result, a stream's item, a problem), and as the platform
    /// reads an answer it kept (a key's replay, a process's recorded step): a member it doesn't know is skipped, one the
    /// platform added since the caller was built or dropped since the answer was kept. The catalog is a published language:
    /// its producer holds what it's sent to <see cref="Options"/>, and its reader tolerates what the producer adds.
    /// Everything else holds: a member the reader requires, its nullability, a value it can't name (an enum's, a choice's case).
    /// </summary>
    internal static JsonSerializerOptions Answers { get; } = Tolerant();

    /// <summary>
    /// A value as what it is, not as it was written: what a process's step's write is keyed by, so a rerun that builds the same
    /// input (in another release, with a nullable member added since) is the same write. A number by its value (1.0 is 1, -0
    /// is 0), an instant at UTC, as a value or a dictionary's key, and a member holding null left out, so leaving it out and
    /// null are one. Any other default is written, as it's a value: whether a member has one is the contract's, which may
    /// change. Written only to be hashed (<see cref="Dispatcher.StepHash"/>, which also writes each number a value object's
    /// own converter wrote by its value), never read.
    /// </summary>
    internal static JsonSerializerOptions Canonical { get; } = CreateCanonical();

    private static JsonSerializerOptions CreateCanonical()
    {
        var canonical = new JsonSerializerOptions(Options)
        {
            TypeInfoResolver = Options.TypeInfoResolver!.WithAddedModifier(LeaveOutNulls),
        };
        canonical.Converters.Insert(0, new CanonicalValue<decimal>(d => d == 0 ? "0" : d.ToString("G29", CultureInfo.InvariantCulture)));
        canonical.Converters.Insert(0, new CanonicalValue<double>(d => d == 0 ? "0" : d.ToString("R", CultureInfo.InvariantCulture)));
        canonical.Converters.Insert(0, new CanonicalValue<float>(f => f == 0 ? "0" : ((double)f).ToString("R", CultureInfo.InvariantCulture)));
        canonical.Converters.Insert(0, new CanonicalValue<DateTimeOffset>(t => t.UtcDateTime.ToString("O", CultureInfo.InvariantCulture)));
        canonical.Converters.Insert(0, new CanonicalValue<DateTime>(t =>
            (t.Kind == DateTimeKind.Local ? t.ToUniversalTime() : t).ToString("O", CultureInfo.InvariantCulture)));
        canonical.MakeReadOnly();
        return canonical;
    }

    private static void LeaveOutNulls(JsonTypeInfo type)
    {
        if (type.Kind != JsonTypeInfoKind.Object)
        {
            return;
        }
        foreach (var property in type.Properties)
        {
            var written = property.ShouldSerialize;
            property.ShouldSerialize = (owner, value) => value is not null && (written?.Invoke(owner, value) ?? true);
        }
    }

    /// <summary>A value written as one canonical string, for <see cref="Canonical"/> alone.</summary>
    private sealed class CanonicalValue<T>(Func<T, string> write) : JsonConverter<T>
    {
        public override T Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            throw new NotSupportedException("The canonical form is written to be hashed, never read.");

        public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options) => writer.WriteStringValue(write(value));

        public override T ReadAsPropertyName(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            throw new NotSupportedException("The canonical form is written to be hashed, never read.");

        public override void WriteAsPropertyName(Utf8JsonWriter writer, T value, JsonSerializerOptions options) => writer.WritePropertyName(write(value));
    }

    private static JsonSerializerOptions Tolerant()
    {
        var answers = new JsonSerializerOptions(Options) { UnmappedMemberHandling = JsonUnmappedMemberHandling.Skip };
        answers.MakeReadOnly();
        return answers;
    }

    private static JsonSerializerOptions Create()
    {
        var o = new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
            RespectNullableAnnotations = true,
            RespectRequiredConstructorParameters = true,
            // Names are read case-blind (Web's default), so a member sent twice in two cases would bind as its order said: one
            // request would be another under the same idempotency key. Sent twice is refused, however it's spelled.
            AllowDuplicateProperties = false,
            DefaultIgnoreCondition = JsonIgnoreCondition.Never,
            // A number is a number on the wire, as its schema says: Web's defaults would also read one from a string.
            NumberHandling = JsonNumberHandling.Strict,
            // A subtype's discriminator wherever the caller puts it among its members, as its schema allows.
            AllowOutOfOrderMetadataProperties = true,
            // An API's JSON, never embedded in HTML: '+' in a timestamp reads as '+'.
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            // A resolver of Levee's own, sealed, with nothing to add to: no modifier can be slipped in before first use.
            TypeInfoResolver = new ClosedResolver(),
        };
        // A value object's converter is handed only the JSON its [ValueObject] says it writes.
        o.Converters.Add(new ValueObjectWire());
        o.Converters.Add(new EnumNames());
        o.MakeReadOnly();
        return o;
    }

    private interface IValueObjectWire;

    /// <summary>
    /// An enum as the catalog shows it: one of its members' names, camel cased, read whatever its case. Nothing else is read
    /// (a number, names joined by commas) and nothing else is written, so every value on the wire is one the contract names.
    /// </summary>
    private sealed class EnumNames : JsonConverterFactory
    {
        public override bool CanConvert(Type typeToConvert) => typeToConvert.IsEnum;

        public override JsonConverter CreateConverter(Type typeToConvert, JsonSerializerOptions options) =>
            (JsonConverter)Activator.CreateInstance(typeof(Named<>).MakeGenericType(typeToConvert))!;

        private sealed class Named<T> : JsonConverter<T>
            where T : struct, Enum
        {
            private readonly Dictionary<string, T> _byName = new(StringComparer.OrdinalIgnoreCase);
            private readonly Dictionary<T, string> _names = [];

            public Named()
            {
                foreach (var name in Enum.GetNames<T>())
                {
                    var value = Enum.Parse<T>(name);
                    var written = JsonNamingPolicy.CamelCase.ConvertName(name);
                    _byName.TryAdd(written, value);
                    _names.TryAdd(value, written);
                }
            }

            public override T Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
                reader.TokenType == JsonTokenType.String ? Parse(reader.GetString()!) : throw Unnamed(reader.TokenType.ToString());

            public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options) => writer.WriteStringValue(Name(value));

            public override T ReadAsPropertyName(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) => Parse(reader.GetString()!);

            public override void WriteAsPropertyName(Utf8JsonWriter writer, T value, JsonSerializerOptions options) => writer.WritePropertyName(Name(value));

            private T Parse(string name) => _byName.TryGetValue(name, out var value) ? value : throw Unnamed($"'{name}'");

            private string Name(T value) =>
                _names.TryGetValue(value, out var name) ? name : throw new JsonException($"{typeof(T).Name} names no member {value}, so the wire has no name to write it by.");

            private static JsonException Unnamed(string read) =>
                new($"{read} isn't one of {typeof(T).Name}'s names: {string.Join(", ", Enum.GetNames<T>().Select(JsonNamingPolicy.CamelCase.ConvertName))}.");
        }
    }

    /// <summary>A value object: written by its own converter as the one scalar its <see cref="ValueObjectAttribute"/> names.</summary>
    internal static bool IsValueObject(Type type) => Options.GetTypeInfo(type).Converter is IValueObjectWire;

    private sealed class ClosedResolver : IJsonTypeInfoResolver
    {
        private readonly DefaultJsonTypeInfoResolver _inner = new();

        public JsonTypeInfo? GetTypeInfo(Type type, JsonSerializerOptions options) => _inner.GetTypeInfo(type, options);
    }


    /// <summary>
    /// What a value object's schema promises (a string, a number), held on the way in: JSON of another kind is refused before
    /// its converter sees it, so a converter that would take anything can't make the schema a lie.
    /// </summary>
    private sealed class ValueObjectWire : JsonConverterFactory
    {
        public override bool CanConvert(Type typeToConvert) =>
            typeToConvert.GetCustomAttributes(typeof(ValueObjectAttribute), inherit: false) is [ValueObjectAttribute]
            && typeToConvert.GetCustomAttributes(typeof(JsonConverterAttribute), inherit: false) is [JsonConverterAttribute];

        public override JsonConverter CreateConverter(Type typeToConvert, JsonSerializerOptions options)
        {
            var declared = (ValueObjectAttribute)typeToConvert.GetCustomAttributes(typeof(ValueObjectAttribute), inherit: false)[0];
            var attribute = (JsonConverterAttribute)typeToConvert.GetCustomAttributes(typeof(JsonConverterAttribute), inherit: false)[0];
            // A library's attribute deriving JsonConverterAttribute makes its converter itself, naming no type.
            var inner = attribute.ConverterType is { } converterType
                ? (JsonConverter)Activator.CreateInstance(converterType)!
                : attribute.CreateConverter(typeToConvert)
                    ?? throw new InvalidOperationException($"{attribute.GetType().Name} on {typeToConvert.Name} makes no converter.");
            if (inner is JsonConverterFactory factory)
            {
                inner = factory.CreateConverter(typeToConvert, options)!;
            }
            var accepts = Describe(typeToConvert, declared.Wire).Tokens;
            return (JsonConverter)Activator.CreateInstance(typeof(Checked<>).MakeGenericType(typeToConvert), inner, declared, accepts)!;
        }

        private sealed class Checked<T>(JsonConverter<T> inner, ValueObjectAttribute declared, JsonTokenType[] accepts) : JsonConverter<T>, IValueObjectWire
        {
            public override T? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
                accepts.Contains(reader.TokenType)
                    ? inner.Read(ref reader, typeToConvert, options)
                    : throw new JsonException($"{typeof(T).Name} is written as {declared.Wire.Name}, not {reader.TokenType}.");

            public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options)
            {
                if (!IsUnset(value))
                {
                    inner.Write(writer, value, options);
                    return;
                }
                // A struct's default was never made by its parse, but may still be a value (a quantity of 0): written aside
                // first, it's let through only as the scalar its schema promises, never a null its converter writes for it.
                var written = new System.Buffers.ArrayBufferWriter<byte>();
                using (var probe = new Utf8JsonWriter(written, new JsonWriterOptions { Encoder = options.Encoder }))
                {
                    try
                    {
                        inner.Write(probe, value, options);
                    }
                    catch (Exception e)
                    {
                        throw Unset(e.GetType().Name, e);
                    }
                }
                var reader = new Utf8JsonReader(written.WrittenSpan);
                if (!reader.Read() || !accepts.Contains(reader.TokenType))
                {
                    throw Unset(written.WrittenCount == 0 ? "nothing" : reader.TokenType.ToString().ToLowerInvariant(), null);
                }
                writer.WriteRawValue(written.WrittenSpan, skipInputValidation: true);
            }

            // A dictionary keyed by the value object: its key is the converter's own, as System.Text.Json would ask it.
            public override T ReadAsPropertyName(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
                inner.ReadAsPropertyName(ref reader, typeToConvert, options);

            public override void WriteAsPropertyName(Utf8JsonWriter writer, T value, JsonSerializerOptions options)
            {
                try
                {
                    inner.WriteAsPropertyName(writer, value!, options);
                }
                catch (Exception e) when (IsUnset(value))
                {
                    throw Unset(e.GetType().Name, e);
                }
            }

            private static bool IsUnset(T value) => typeof(T).IsValueType && EqualityComparer<T>.Default.Equals(value, default!);

            private UnsetValueObjectException Unset(string wrote, Exception? inner) =>
                new(ContractChecks.UnsetValueObject.Format(typeof(T).Name, wrote, declared.Wire.Name), inner);
        }
    }

    private static readonly Dictionary<Type, string> Formats = new()
    {
        [typeof(Guid)] = "uuid", [typeof(DateOnly)] = "date", [typeof(TimeOnly)] = "time", [typeof(TimeSpan)] = "duration",
        [typeof(DateTimeOffset)] = "date-time", [typeof(DateTime)] = "date-time", [typeof(Uri)] = "uri",
    };

    /// <summary>
    /// What a value object's wire is, once: the JSON tokens its converter is handed and the schema every client is shown, so
    /// the two can't disagree. One JSON scalar, and never an enum: an enum is a contract's own type, its names the catalog's.
    /// </summary>
    private static (JsonTokenType[] Tokens, JsonObject Schema) Describe(Type value, Type wire)
    {
        var w = Nullable.GetUnderlyingType(wire) ?? wire;
        if (w.IsEnum)
        {
            throw new InvalidOperationException(ContractChecks.ValueObjectEnum.Format(value.Name, w.Name));
        }
        // Which wires a value object may write is the build's set (ContractLanguage.ValueWires): what follows only says how each is written.
        if (w.Assembly.IsDefined(typeof(LeveeRoleAttribute), inherit: false) || w.FullName is not { } name || !ContractLanguage.ValueWires.Contains(name))
        {
            throw new InvalidOperationException(
                $"{value.Name} is a value object written as {wire.Name}, which isn't one JSON value. A value object is one JSON scalar: a string, "
                + "number, bool, Guid or date (LEVEE104).");
        }
        if (Formats.TryGetValue(w, out var format))
        {
            return ([JsonTokenType.String], new JsonObject { ["type"] = "string", ["format"] = format });
        }
        return Type.GetTypeCode(w) switch
        {
            TypeCode.String or TypeCode.Char => ([JsonTokenType.String], new JsonObject { ["type"] = "string" }),
            TypeCode.Boolean => ([JsonTokenType.True, JsonTokenType.False], new JsonObject { ["type"] = "boolean" }),
            TypeCode.Byte or TypeCode.SByte or TypeCode.Int16 or TypeCode.UInt16 or TypeCode.Int32 or TypeCode.UInt32 or TypeCode.Int64
                or TypeCode.UInt64 => ([JsonTokenType.Number], new JsonObject { ["type"] = "integer" }),
            TypeCode.Single or TypeCode.Double or TypeCode.Decimal => ([JsonTokenType.Number], new JsonObject { ["type"] = "number" }),
            _ => throw new System.Diagnostics.UnreachableException($"ContractLanguage.ValueWires names {w.FullName}, which nothing here writes."),
        };
    }

    /// <summary>The JSON Schema of a contract type as the wire carries it, <see cref="SecretAttribute"/> inputs write-only: what every projection shows.</summary>
    /// <summary>
    /// The schema of <paramref name="type"/> on the wire; <paramref name="nullable"/> says whether a reference type at its top
    /// may be null, which the type alone can't (a contract's <c>string?</c> result is a <c>string</c>).
    /// </summary>
    internal static JsonNode Schema(Type type, JsonSerializerOptions? options, bool nullable) => OrNullable(Schema(type, options), nullable);

    /// <summary>
    /// The schema of an answer: as <see cref="Schema(Type, JsonSerializerOptions?, bool)"/>, but a <see cref="SecretAttribute"/>
    /// member is shown, not write-only, since an answer is where a secret is handed over once (an issued token).
    /// </summary>
    internal static JsonNode AnswerSchema(Type type, JsonSerializerOptions? options, bool nullable) => AnswerSchema(type, options, ContractNulls.Of(type, nullable));

    /// <summary>As <see cref="AnswerSchema(Type, JsonSerializerOptions?, bool)"/>, null where <paramref name="nulls"/> takes it at every depth: an operation's result as its descriptor holds it.</summary>
    internal static JsonNode AnswerSchema(Type type, JsonSerializerOptions? options, ContractNulls nulls) => OrNullable(Exported(type, options, answer: true, nulls), nulls.TakesNull);

    private static JsonNode OrNullable(JsonNode schema, bool nullable) =>
        schema is var node && nullable && !AllowsNull(node) && node is not JsonObject { Count: 0 }
            ? node is JsonObject { } typed && typed["type"] is JsonValue
                ? OrNull(typed)
                : new JsonObject { ["anyOf"] = new JsonArray(node, new JsonObject { ["type"] = "null" }) }
            : node;

    /// <summary>A schema of one type that admits null too: by its type, and by its values when it lists them.</summary>
    private static JsonObject OrNull(JsonObject node)
    {
        node["type"] = new JsonArray(node["type"]!.GetValue<string>(), "null");
        if (node["enum"] is JsonArray names)
        {
            names.Add(null);
        }
        return node;
    }

    internal static JsonNode Schema(Type type, JsonSerializerOptions? options = null) => Exported(type, options, answer: false, ContractWire.Root);

    private static JsonNode Exported(Type type, JsonSerializerOptions? options, bool answer, ContractNulls nulls)
    {
        var schema = Exporting(type, options, answer);
        HoldNulls(schema, type, nulls, options ?? Options, 0);
        return schema;
    }

    /// <summary>
    /// The exporter's schema says null by the type alone, below its own place: a list's items never, a generic record's member
    /// as its parameter would. Each place says what the contract wire holds instead, as <see cref="ContractNulls"/> does. A
    /// <c>$ref</c> (a type that holds itself) is left as it was first written.
    /// </summary>
    private static void HoldNulls(JsonNode? schema, Type type, ContractNulls nulls, JsonSerializerOptions options, int depth)
    {
        if (schema is not JsonObject node || depth > 32 || node.ContainsKey("$ref"))
        {
            return;
        }
        type = Nullable.GetUnderlyingType(type) ?? type;
        var info = options.GetTypeInfo(type);
        switch (info.Kind)
        {
            case JsonTypeInfoKind.Enumerable when info.ElementType is { } item:
                Place(node, "items", item, ContractNulls.ItemOf(type, nulls), options, depth);
                break;
            case JsonTypeInfoKind.Dictionary when info.ElementType is { } value:
                Place(node, "additionalProperties", value, ContractNulls.ItemOf(type, nulls), options, depth);
                break;
            // A choice is a case for each of its records, each held as that record is.
            case JsonTypeInfoKind.Object when info.PolymorphismOptions is { } choice && node["anyOf"] is JsonArray cases:
                foreach (var each in cases.OfType<JsonObject>())
                {
                    if (each["properties"]?[choice.TypeDiscriminatorPropertyName] is JsonObject said
                        && (said["const"] ?? said["enum"]?.AsArray().FirstOrDefault()) is JsonValue value
                        && choice.DerivedTypes.FirstOrDefault(d => d.TypeDiscriminator?.ToString() == value.ToString()) is { DerivedType: { } derived })
                    {
                        HoldNulls(each, derived, ContractNulls.Of(derived, takesNull: false), options, depth + 1);
                    }
                }
                break;
            case JsonTypeInfoKind.Object when info.PolymorphismOptions is null && node["properties"] is JsonObject members:
                foreach (var member in info.Properties)
                {
                    if (members.ContainsKey(member.Name))
                    {
                        Place(members, member.Name, member.PropertyType, ContractNulls.MemberNulls(type, member, nulls), options, depth);
                    }
                }
                break;
        }
    }

    private static void Place(JsonObject holder, string key, Type type, ContractNulls nulls, JsonSerializerOptions options, int depth)
    {
        if (holder[key] is not JsonObject place)
        {
            return;
        }
        if (!type.IsValueType)
        {
            if (nulls.TakesNull && place["type"] is JsonValue && !AllowsNull(place))
            {
                OrNull(place);
            }
            else if (!nulls.TakesNull && place["type"] is JsonArray types && types.Count == 2 && types.Any(t => t?.GetValue<string>() == "null"))
            {
                place["type"] = types.First(t => t?.GetValue<string>() != "null")!.GetValue<string>();
                if (place["enum"] is JsonArray names)
                {
                    names.Remove(names.FirstOrDefault(n => n is null));
                }
            }
        }
        HoldNulls(place, type, nulls, options, depth + 1);
    }

    private static JsonNode Exporting(Type type, JsonSerializerOptions? options, bool answer)
    {
        var exporter = new JsonSchemaExporterOptions
        {
            TreatNullObliviousAsNonNullable = true,
            TransformSchemaNode = (context, node) =>
            {
                // A converter of the app's writes the value its own way (a typed id as a string): the contract's shape isn't the
                // wire's. A value object says what it writes; anything else promises no shape rather than the wrong one.
                var underlying = Nullable.GetUnderlyingType(context.TypeInfo.Type);
                var declared = (underlying ?? context.TypeInfo.Type).GetCustomAttributes(typeof(ValueObjectAttribute), inherit: false) is [ValueObjectAttribute v] ? v : null;
                // An enum's converter is the wire's own (EnumNames), which the exporter knows no shape for: its names are given here.
                if ((underlying ?? context.TypeInfo.Type).IsEnum && context.PropertyInfo?.CustomConverter is null)
                {
                    node = Keeping(node, EnumSchema(underlying ?? context.TypeInfo.Type, nullable: underlying is not null));
                }
                // A nullable value object's converter is the serializer's own wrapper, so the exporter knows no shape for it either.
                else if (declared is not null && (underlying is not null || !BuiltIn(context.TypeInfo.Converter)
                    || context.PropertyInfo?.CustomConverter is { } wrapped && !BuiltIn(wrapped)))
                {
                    // Whether the member may be null is the member's: a converter-backed reference has no shape of its own to say so.
                    node = WireSchema(underlying ?? context.TypeInfo.Type, declared, underlying is not null || context.PropertyInfo is { IsGetNullable: true } || AllowsNull(node));
                }
                else if ((context.PropertyInfo?.CustomConverter is { } own && !BuiltIn(own)) || !BuiltIn(context.TypeInfo.Converter))
                {
                    node = new JsonObject();
                }
                // A member with a default whose type has no shape of the exporter's own is never transformed on its own (it's
                // written as just its default), so its enum or value object is filled in here, from the object that holds it.
                if (node is JsonObject { } holder && holder["properties"] is JsonObject members)
                {
                    foreach (var member in context.TypeInfo.Properties)
                    {
                        var memberType = Nullable.GetUnderlyingType(member.PropertyType) ?? member.PropertyType;
                        if (members[member.Name] is JsonObject written && written["type"] is null
                            && (memberType.IsEnum && member.CustomConverter is null
                                ? EnumSchema(memberType, nullable: memberType != member.PropertyType)
                                : memberType.GetCustomAttributes(typeof(ValueObjectAttribute), inherit: false) is [ValueObjectAttribute skipped]
                                    ? WireSchema(memberType, skipped, memberType != member.PropertyType || member.IsGetNullable)
                                    : null) is JsonObject filled)
                        {
                            if (Described(member) is { } describedBy)
                            {
                                filled["description"] = describedBy;
                            }
                            Counted(filled, UnitOf(memberType) ?? UnitOf(member.AttributeProvider));
                            foreach (var (key, value) in written.ToList())
                            {
                                filled[key] = value?.DeepClone();
                            }
                            members[member.Name] = filled;
                        }
                    }
                }
                if (node is JsonObject described && (context.PropertyInfo is { } property ? Described(property) : Described(context.TypeInfo.Type)) is { } description)
                {
                    described["description"] = description;
                }
                // The exporter writes nothing of a list's or a map's value objects (their converter is theirs): each is its wire's scalar.
                if (node is JsonObject collection && context.TypeInfo is { Kind: JsonTypeInfoKind.Enumerable or JsonTypeInfoKind.Dictionary, ElementType: { } element }
                    && (context.TypeInfo.Kind == JsonTypeInfoKind.Enumerable ? "items" : "additionalProperties") is var place && collection[place] is null
                    && (Nullable.GetUnderlyingType(element) ?? element) is var held
                    && held.GetCustomAttributes(typeof(ValueObjectAttribute), inherit: false) is [ValueObjectAttribute each])
                {
                    collection[place] = Counted(WireSchema(held, each, nullable: held != element), UnitOf(held));
                }
                // A list's unit is its items'. A value object's own unit is what it's counted in, whatever a member says of it: the
                // build refuses the two disagreeing, but a type only a route reads (a LeveeBody's) isn't the build's to read.
                if (node is JsonObject counted && context.PropertyInfo is { } measured)
                {
                    var listed = context.TypeInfo is { Kind: JsonTypeInfoKind.Enumerable, ElementType: { } item } ? Nullable.GetUnderlyingType(item) ?? item : null;
                    Counted(listed is null ? counted : counted["items"], UnitOf(listed ?? underlying ?? context.TypeInfo.Type) ?? UnitOf(measured.AttributeProvider));
                }
                else if (node is JsonObject value)
                {
                    Counted(value, UnitOf(underlying ?? context.TypeInfo.Type));
                }
                if (!answer && Marked(context.PropertyInfo?.AttributeProvider, context.PropertyInfo?.DeclaringType, typeof(SecretAttribute)) && node is JsonObject obj)
                {
                    obj["writeOnly"] = true;
                }
                return node;
            },
        };
        return (options ?? Options).GetJsonSchemaAsNode(type, exporter);
    }

    /// <summary>Where a number's <see cref="UnitAttribute"/> is published in a schema: Levee's own annotation, as the OpenAPI document's <c>x-levee-*</c> are.</summary>
    internal const string UnitKeyword = "x-levee-unit";

    /// <summary><paramref name="schema"/> with <paramref name="unit"/> on it when it's a number's; anything else counts nothing.</summary>
    private static JsonNode? Counted(JsonNode? schema, string? unit)
    {
        static bool Numeric(JsonNode? type) => type?.GetValue<string>() is "integer" or "number";
        if (unit is not null && schema is JsonObject { } number && (number["type"] is JsonArray types ? types.Any(Numeric) : Numeric(number["type"])))
        {
            number[UnitKeyword] = unit;
        }
        return schema;
    }

    /// <summary>A member's own <c>[Unit]</c>, or a value object's type's; one that names nothing says nothing.</summary>
    private static string? UnitOf(System.Reflection.ICustomAttributeProvider? provider) =>
        provider?.GetCustomAttributes(typeof(UnitAttribute), inherit: false) is [UnitAttribute { Name: var name }, ..] && !string.IsNullOrWhiteSpace(name) ? name : null;

    /// <summary>A member's own <c>[Description]</c>, or else its wire name's term in its record's assembly's <see cref="VocabularyAttribute"/>.</summary>
    private static string? Described(JsonPropertyInfo member) =>
        Described(member.AttributeProvider) ?? (Terms(member.DeclaringType.Assembly) is { } terms && terms.TryGetValue(member.Name, out var term) ? term : null);

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<System.Reflection.Assembly, Dictionary<string, string>?> Vocabulary = new();

    /// <summary>
    /// The terms an assembly's vocabulary declares, each named as a member is on the wire, or null when it declares none or
    /// names another assembly's (LEVEE122), whose build may not be the one the catalog was written from.
    /// </summary>
    private static Dictionary<string, string>? Terms(System.Reflection.Assembly assembly) => Vocabulary.GetOrAdd(assembly, a =>
        a.GetCustomAttributes(typeof(VocabularyAttribute), inherit: false) is [VocabularyAttribute { Terms: { } terms }] && terms.Assembly == a
            ? Vocabularies.Terms(terms.GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.DeclaredOnly)
                .Select(f => (f.GetCustomAttributes(typeof(JsonPropertyNameAttribute), inherit: false) is [JsonPropertyNameAttribute named] ? (string?)named.Name : JsonNamingPolicy.CamelCase.ConvertName(f.Name),
                    f.IsLiteral ? f.GetRawConstantValue() as string : null)))
            : null);

    /// <summary>A member's or a type's own <c>[Description]</c>: an empty one says nothing.</summary>
    private static string? Described(System.Reflection.ICustomAttributeProvider? provider) =>
        provider?.GetCustomAttributes(typeof(System.ComponentModel.DescriptionAttribute), inherit: true) is [System.ComponentModel.DescriptionAttribute { Description: { Length: > 0 } text }, ..]
            ? text
            : null;

    private static bool BuiltIn(JsonConverter converter) => converter.GetType().Assembly == typeof(JsonSerializer).Assembly;

    private static bool AllowsNull(JsonNode node) =>
        node is JsonObject o && o["type"] is JsonArray types && types.Any(t => t?.GetValue<string>() == "null");

    /// <summary>An enum's names as <see cref="EnumNames"/> writes them, and null if the member allows it.</summary>
    private static JsonObject EnumSchema(Type type, bool nullable)
    {
        var names = new JsonArray([.. Enum.GetNames(type).Select(n => (JsonNode)JsonNamingPolicy.CamelCase.ConvertName(n))]);
        var schema = new JsonObject { ["type"] = "string", ["enum"] = names };
        return nullable ? OrNull(schema) : schema;
    }

    /// <summary><paramref name="shape"/>, with what the exporter said of the value besides its shape (its default) kept.</summary>
    private static JsonObject Keeping(JsonNode node, JsonObject shape)
    {
        foreach (var (key, value) in node is JsonObject said ? said.ToList() : [])
        {
            if (key is not ("type" or "enum"))
            {
                shape[key] = value?.DeepClone();
            }
        }
        return shape;
    }

    /// <summary>The schema of what a value object's converter writes, with its format and pattern, and null if the member allows it.</summary>
    private static JsonObject WireSchema(Type value, ValueObjectAttribute declared, bool nullable)
    {
        var wire = Describe(value, declared.Wire).Schema;
        if (declared.Format is { } format)
        {
            wire["format"] = format;
        }
        if (declared.Pattern is { } pattern)
        {
            wire["pattern"] = pattern;
        }
        return nullable ? OrNull(wire) : wire;
    }

    /// <summary>
    /// <paramref name="value"/> as the audit keeps it: every <see cref="SecretAttribute"/> and <see cref="PersonalAttribute"/>
    /// value replaced as the serializer writes it, so wherever the serializer goes (nested records and collections, nullable
    /// values, interfaces, derived and fallback types) and under the name it gives each member.
    /// </summary>
    internal static string Redact(object value, Type type, JsonSerializerOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(value);
        var json = options ?? Options;
        return JsonSerializer.Serialize(value, type, RedactingOf(json));
    }

    /// <summary>
    /// The first <see cref="SecretAttribute"/> member <paramref name="value"/> carries, by its type and by the types its
    /// members actually have (an implementation behind an interface), or null: what decides whether a job's input is sealed.
    /// </summary>
    internal static string? FindSecretIn(object value, Type type, JsonSerializerOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(value);
        var json = options ?? Options;
        if (FindSecret(type, json) is { } declared)
        {
            return declared;
        }
        FoundSecret = null;
        JsonSerializer.SerializeToUtf8Bytes(value, type, RedactingOf(json));
        var found = FoundSecret;
        FoundSecret = null;
        return found;
    }

    /// <summary>
    /// <paramref name="value"/> written canonically (<see cref="Canonical"/>) with each <see cref="SecretAttribute"/> value as
    /// its marker, or null where it carries none: where a key's kept hash takes a secret's place from, since a secret of few
    /// values (a tax id, a PIN) is found from its digest by trying each.
    /// </summary>
    internal static JsonElement? WithoutSecrets(object value, Type type)
    {
        ArgumentNullException.ThrowIfNull(value);
        FoundSecret = null;
        var written = JsonSerializer.SerializeToElement(value, type, RedactingOf(Canonical, secretsOnly: true));
        var found = FoundSecret;
        FoundSecret = null;
        return found is null ? null : written;
    }

    /// <summary>
    /// <paramref name="node"/>, JSON <paramref name="options"/> wrote or will read as <paramref name="type"/>, held to that
    /// type's shape by its contract alone, never a value of it or a getter of its: each value marked
    /// <see cref="SecretAttribute"/> (and, with <paramref name="personal"/>, <see cref="PersonalAttribute"/>) replaced by its
    /// marker wherever it is (the whole of it, a member, an element, a dictionary's value), and, with <paramref name="pruned"/>,
    /// each member the type doesn't name left out. A value a converter writes whole (the type's, or its property's) is its
    /// marker where what its type carries is marked, as <see cref="Redact"/> writes it. Every other value stays as written.
    /// </summary>
    internal static Masked Mask(JsonNode? node, Type type, JsonSerializerOptions options, bool personal, bool pruned)
    {
        var walk = new MaskWalk(options, personal, pruned);
        return new(walk.Value(node, type, wholeByConverter: false), walk.Marked, walk.Unaccounted);
    }

    /// <summary>
    /// What <see cref="Mask"/> left: the node in the given one's place, whether it marked anything, and whether a value's marks
    /// couldn't be told from its contract (a declared type's derived ones, a dictionary's marked key, an object or a list a
    /// converter reads as it will), so it's neither kept nor shown.
    /// </summary>
    internal sealed record Masked(JsonNode? Node, bool Marked, bool Unaccounted);

    /// <summary>
    /// Whether every value of <paramref name="type"/>'s shape, as <paramref name="options"/> write it, is the type its contract
    /// declares: each object's type, and each a converter writes whole, sealed (or a value type) and none declaring derived
    /// ones, so a member's marks read from the declared contract are the ones its value carries, with no override of a
    /// getter's to mark it otherwise. A collection is judged by its elements, which its own type doesn't write.
    /// </summary>
    internal static bool Closed(Type type, JsonSerializerOptions options) => Closed(type, options, []);

    private static bool Closed(Type type, JsonSerializerOptions options, HashSet<Type> seen)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;
        if (!seen.Add(type))
        {
            return true;
        }
        var info = options.GetTypeInfo(type);
        return info.Kind switch
        {
            // A member its own converter writes is written as that converter will, whatever its type's contract says: unprovable.
            JsonTypeInfoKind.Object => (type.IsSealed || type.IsValueType) && info.PolymorphismOptions is null
                && info.Properties.Where(p => !Ignored(p)).All(p => p.CustomConverter is null && Closed(p.PropertyType, options, seen)),
            JsonTypeInfoKind.Enumerable or JsonTypeInfoKind.Dictionary => info.ElementType is not { } element || Closed(element, options, seen),
            // Written whole by a converter, which may read a derived type's getter: closed only where no derived type can be.
            _ => type.IsSealed || type.IsValueType,
        };
    }

    private sealed class MaskWalk(JsonSerializerOptions options, bool personal, bool pruned)
    {
        public bool Marked { get; private set; }

        public bool Unaccounted { get; private set; }

        private bool Applies(string? mark) => mark == "[secret]" || (personal && mark == "[personal]");

        private JsonValue Marker(string mark)
        {
            Marked = true;
            return JsonValue.Create(mark);
        }

        /// <summary>What stands in <paramref name="node"/>'s place: its marker, or the node itself, what it holds masked.</summary>
        public JsonNode? Value(JsonNode? node, Type type, bool wholeByConverter)
        {
            if (node is null)
            {
                return null;
            }
            type = Nullable.GetUnderlyingType(type) ?? type;
            var info = options.GetTypeInfo(type);
            // Written whole by a converter, or in a shape its contract doesn't walk: all there is to go by is what its type carries.
            if (wholeByConverter || info.Kind == JsonTypeInfoKind.None || !Walks(node, info))
            {
                // An object or a list a converter reads as it will: what else it holds, under any name, its contract can't tell.
                if (node is JsonObject or JsonArray)
                {
                    Unaccounted = true;
                }
                return Applies(CarriedMark(type)) ? Marker(CarriedMark(type)!) : node;
            }
            if (Applies(Mark(type, type)))
            {
                return Marker(Mark(type, type)!);
            }
            // A declared type its derived ones may stand in for, or a key the wire writes as a name: what they carry can't be told here.
            if (info.PolymorphismOptions?.DerivedTypes.Any(d => Applies(CarriedMark(d.DerivedType))) == true
                || (info.Kind == JsonTypeInfoKind.Dictionary && info.KeyType is { } key && Applies(CarriedMark(key))))
            {
                Unaccounted = true;
            }
            switch (node)
            {
                case JsonArray items:
                    for (var at = 0; at < items.Count; at++)
                    {
                        Replace(items[at], Value(items[at], info.ElementType!, wholeByConverter: false), masked => items[at] = masked);
                    }
                    return node;
                case JsonObject entries when info.Kind == JsonTypeInfoKind.Dictionary:
                    foreach (var (name, entry) in entries.ToList())
                    {
                        Replace(entry, Value(entry, info.ElementType!, wholeByConverter: false), masked => entries[name] = masked);
                    }
                    return node;
                default:
                    var members = (JsonObject)node;
                    var comparer = options.PropertyNameCaseInsensitive ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
                    var named = info.Properties.Where(p => !Ignored(p)).GroupBy(p => p.Name, comparer).ToDictionary(g => g.Key, g => g.First(), comparer);
                    foreach (var (name, member) in members.ToList())
                    {
                        if (!named.TryGetValue(name, out var property))
                        {
                            if (pruned)
                            {
                                members.Remove(name);
                            }
                            continue;
                        }
                        var mark = Mark(property.AttributeProvider, info.Type);
                        var masked = Applies(mark) ? Marker(mark!) : Value(member, property.PropertyType, wholeByConverter: property.CustomConverter is not null);
                        Replace(member, masked, replaced => members[name] = replaced);
                    }
                    return node;
            }
        }

        private static bool Walks(JsonNode node, System.Text.Json.Serialization.Metadata.JsonTypeInfo info) => (node, info.Kind) switch
        {
            (JsonArray, JsonTypeInfoKind.Enumerable) => info.ElementType is not null,
            (JsonObject, JsonTypeInfoKind.Dictionary) => info.ElementType is not null,
            (JsonObject, JsonTypeInfoKind.Object) => true,
            _ => false,
        };

        private static void Replace(JsonNode? node, JsonNode? masked, Action<JsonNode?> put)
        {
            if (!ReferenceEquals(node, masked))
            {
                put(masked);
            }
        }
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<JsonSerializerOptions, JsonSerializerOptions> Redacting = [];

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<JsonSerializerOptions, JsonSerializerOptions> Unsecreting = [];

    /// <summary>
    /// The same options, each marked member written as its marker by its own contract, and each value a converter writes
    /// whole (a value object's own converter) written as its marker when its type carries one; with
    /// <paramref name="secretsOnly"/>, a <see cref="PersonalAttribute"/> value is written as it is.
    /// </summary>
    private static JsonSerializerOptions RedactingOf(JsonSerializerOptions json, bool secretsOnly = false) =>
        (secretsOnly ? Unsecreting : Redacting).GetValue(json, o =>
        {
            var redacting = new JsonSerializerOptions(o)
            {
                TypeInfoResolver = (o.TypeInfoResolver ?? new DefaultJsonTypeInfoResolver()).WithAddedModifier(info => MarkMembers(info, o, secretsOnly)),
            };
            // Ahead of the app's converters and the types' own: an opaque value that carries a mark is written as its marker.
            redacting.Converters.Insert(0, new OpaqueMarkedFactory(o, secretsOnly));
            redacting.MakeReadOnly();
            return redacting;
        });

    private static string? Kept(string? mark, bool secretsOnly) => secretsOnly && mark != "[secret]" ? null : mark;

    // The member about to be written, when its mark depends on the value's own type: set by its getter, taken by its converter,
    // which the serializer calls right after, on the same thread.
    [ThreadStatic]
    private static string? _pending;

    [ThreadStatic]
    private static string? FoundSecret;

    /// <summary>A value whose contract shows no members (a converter writes it whole) and whose type carries a mark.</summary>
    private static bool Opaque(Type type, JsonSerializerOptions json, bool secretsOnly) =>
        Kept(CarriedMark(type), secretsOnly) is not null && json.GetTypeInfo(type).Kind == JsonTypeInfoKind.None;

    private static void MarkMembers(JsonTypeInfo info, JsonSerializerOptions json, bool secretsOnly)
    {
        if (info.Kind != JsonTypeInfoKind.Object)
        {
            return;
        }
        foreach (var property in info.Properties.Where(p => !p.IsExtensionData))
        {
            if (Kept(Mark(property.AttributeProvider, info.Type), secretsOnly) is { } mark)
            {
                property.CustomConverter = Marker(property.PropertyType, mark, property.Name);
            }
            // The property's own converter writes the value whole: what its type carries can't be told apart, so all of it is.
            else if (property.CustomConverter is not null && Kept(CarriedMark(property.PropertyType), secretsOnly) is { } carried)
            {
                property.CustomConverter = Marker(property.PropertyType, carried, property.Name);
            }
            // Written by a contract another type may stand behind (an interface, a base the serializer falls back to): the value's
            // own type may mark the member.
            // Only where the value's own type could mark it (behind an interface, or a member it overrides), and only where writing it
            // as the serializer would is in this converter's reach: a configured reference handler, or number handling over a
            // collection, is the serializer's alone, so there the member is left to it.
            else if (MayMarkAtRunTime(info, property) && property.Get is { } get && json.ReferenceHandler is null
                && !((property.NumberHandling ?? info.NumberHandling ?? json.NumberHandling) is { } handling && handling.HasFlag(JsonNumberHandling.WriteAsString)
                    && HoldsNumbers(property.PropertyType)))
            {
                var provider = property.AttributeProvider;
                property.Get = owner =>
                {
                    _pending = owner is null ? null : Kept(Mark(provider, owner.GetType()), secretsOnly);
                    return get(owner!);
                };
                property.CustomConverter = (JsonConverter)Activator.CreateInstance(typeof(OwnTypeConverter<>).MakeGenericType(property.PropertyType),
                    property.CustomConverter, property.NumberHandling ?? info.NumberHandling ?? json.NumberHandling, property.Name)!;
            }
        }
    }

    private static bool MayMarkAtRunTime(JsonTypeInfo info, JsonPropertyInfo property) =>
        info.Type.IsInterface
        || (property.AttributeProvider is System.Reflection.PropertyInfo { GetMethod: { IsVirtual: true, IsFinal: false } } && !info.Type.IsSealed);

    /// <summary>A collection of numbers: what number handling formats that this converter can't reproduce (a scalar it can).</summary>
    private static bool HoldsNumbers(Type type) =>
        type != typeof(string) && (type.IsArray ? type.GetElementType() : type.GetInterfaces().Prepend(type)
            .FirstOrDefault(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IEnumerable<>))?.GetGenericArguments()[0]) is { } element
        && (OwnTypeConverterNumbers.Contains(Nullable.GetUnderlyingType(element) ?? element)
            || (element.IsGenericType && element.GetGenericTypeDefinition() == typeof(KeyValuePair<,>)
                && OwnTypeConverterNumbers.Contains(Nullable.GetUnderlyingType(element.GetGenericArguments()[1]) ?? element.GetGenericArguments()[1])));

    private static readonly HashSet<Type> OwnTypeConverterNumbers =
    [
        typeof(int), typeof(long), typeof(short), typeof(byte), typeof(sbyte), typeof(uint), typeof(ulong), typeof(ushort), typeof(float),
        typeof(double), typeof(decimal),
    ];

    private static JsonConverter Marker(Type type, string mark, string member) =>
        (JsonConverter)Activator.CreateInstance(typeof(MarkerConverter<>).MakeGenericType(type), mark, member)!;

    private static void Wrote(string mark, string member)
    {
        if (mark == "[secret]")
        {
            FoundSecret ??= member;
        }
    }

    private sealed class MarkerConverter<T>(string mark, string member) : JsonConverter<T>
    {
        public override bool HandleNull => true;

        public override T Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            throw new NotSupportedException("A redacted value is only written.");

        public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options)
        {
            Wrote(mark, member);
            writer.WriteStringValue(mark);
        }
    }

    /// <summary>
    /// Writes the marker when the value's own type marks the member; otherwise what the serializer would have: the property's
    /// own converter (resolved from a factory), its number handling, the type's converter.
    /// </summary>
    private sealed class OwnTypeConverter<T>(JsonConverter? inner, JsonNumberHandling? numbers, string member) : JsonConverter<T>
    {
        public override bool HandleNull => true;

        public override T Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            throw new NotSupportedException("A redacted value is only written.");

        public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options)
        {
            var mark = _pending;
            _pending = null;
            if (mark is not null)
            {
                Wrote(mark, member);
                writer.WriteStringValue(mark);
            }
            else if (value is null && Resolve(options) is not { HandleNull: true })
            {
                writer.WriteNullValue();
            }
            else if (numbers is { } handling && handling.HasFlag(JsonNumberHandling.WriteAsString) && value is IFormattable number && IsNumber(typeof(T)))
            {
                writer.WriteStringValue(number.ToString(null, System.Globalization.CultureInfo.InvariantCulture));
            }
            else
            {
                Resolve(options).Write(writer, value!, options);
            }
        }

        private JsonConverter<T> Resolve(JsonSerializerOptions options) =>
            (JsonConverter<T>)(inner is JsonConverterFactory factory ? factory.CreateConverter(typeof(T), options)! : inner ?? options.GetConverter(typeof(T)));

        private static bool IsNumber(Type type) => (Nullable.GetUnderlyingType(type) ?? type) is var t
            && (t == typeof(int) || t == typeof(long) || t == typeof(short) || t == typeof(byte) || t == typeof(sbyte) || t == typeof(uint)
                || t == typeof(ulong) || t == typeof(ushort) || t == typeof(float) || t == typeof(double) || t == typeof(decimal));
    }

    private sealed class OpaqueMarkedFactory(JsonSerializerOptions json, bool secretsOnly) : JsonConverterFactory
    {
        public override bool CanConvert(Type typeToConvert) => Opaque(typeToConvert, json, secretsOnly);

        public override JsonConverter CreateConverter(Type typeToConvert, JsonSerializerOptions options) =>
            Marker(typeToConvert, CarriedMark(typeToConvert)!, typeToConvert.Name);
    }

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<Type, string?> Carried = new();

    /// <summary>The strongest mark anywhere in <paramref name="type"/>'s own members, by its CLR shape, or null.</summary>
    private static string? CarriedMark(Type type) => Carried.GetOrAdd(type, t => CarriedMark(t, []));

    private static string? CarriedMark(Type type, HashSet<Type> seen)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;
        // An array carries what its elements do; it has no members of its own to mark.
        if (type.IsArray)
        {
            return type.GetElementType() is { } element ? CarriedMark(element, seen) : null;
        }
        if (type.IsPrimitive || type.IsEnum || type == typeof(string) || !seen.Add(type))
        {
            return null;
        }
        // Every member each declaring type holds (SecretHolding's rule, the generator's too), a base's private ones included, its
        // mark and what its own type carries both counted: a [Personal] member holding a [Secret] is a secret.
        var members = Declaring(type).SelectMany(declaring => declaring.GetProperties(Everything | System.Reflection.BindingFlags.DeclaredOnly)
                .Where(p => SecretHolding.Holds(property: true, instance: true, declaredByCompiler: false, indexer: p.GetIndexParameters().Length > 0,
                    publicRead: p.GetMethod?.IsPublic == true, included: p.IsDefined(typeof(JsonIncludeAttribute), inherit: false)))
                .SelectMany(p => new string?[] { Mark(p, type), CarriedMark(p.PropertyType, seen) })
                .Concat(declaring.GetFields(Everything | System.Reflection.BindingFlags.DeclaredOnly)
                    .Where(f => SecretHolding.Holds(property: false, instance: !f.IsStatic,
                        declaredByCompiler: f.IsDefined(typeof(System.Runtime.CompilerServices.CompilerGeneratedAttribute), inherit: false), indexer: false,
                        publicRead: f.IsPublic, included: f.IsDefined(typeof(JsonIncludeAttribute), inherit: false)))
                    .SelectMany(f => new string?[] { Mark(f, type), CarriedMark(f.FieldType, seen) })))
            .Concat((type.IsGenericType ? type.GetGenericArguments() : []).Select(a => CarriedMark(a, seen)));
        string? strongest = null;
        foreach (var mark in members)
        {
            if (mark == "[secret]")
            {
                return mark;
            }
            strongest ??= mark;
        }
        return strongest;
    }

    /// <summary>The type and what declares its members besides: a class's bases, an interface's own interfaces, each the app's.</summary>
    private static IEnumerable<Type> Declaring(Type type) =>
        (type.IsInterface ? type.GetInterfaces().Prepend(type) : Bases(type)).Where(t => SecretHolding.Walks(t.Namespace));

    private static IEnumerable<Type> Bases(Type type)
    {
        for (var t = type; t is not null; t = t.BaseType)
        {
            yield return t;
        }
    }

    /// <summary>The first <see cref="SecretAttribute"/> property anywhere in <paramref name="type"/>'s wire shape, or null.</summary>
    internal static string? FindSecret(Type type, JsonSerializerOptions? options = null)
    {
        var json = options ?? Options;
        return Find(json.GetTypeInfo(type), json, [], personal: false);
    }

    /// <summary>
    /// The first <see cref="SecretAttribute"/> or <see cref="PersonalAttribute"/> anywhere in <paramref name="type"/>'s wire
    /// shape, or null: when there's none, what the wire wrote is already as the audit keeps it.
    /// </summary>
    internal static string? FindMarked(Type type, JsonSerializerOptions? options = null)
    {
        var json = options ?? Options;
        return Find(json.GetTypeInfo(type), json, [], personal: true);
    }

    /// <summary>What the audit keeps in place of <paramref name="property"/>'s value on <paramref name="owner"/>: its marker, or null for the value.</summary>
    internal static string? Redaction(System.Reflection.PropertyInfo? property, Type owner) => Mark(property, owner);

    private static string? Mark(System.Reflection.ICustomAttributeProvider? property, Type owner) =>
        Marked(property, owner, typeof(SecretAttribute)) ? "[secret]"
        : Marked(property, owner, typeof(PersonalAttribute)) ? "[personal]"
        : null;

    /// <summary>
    /// Marked on the member itself, on any member it overrides, or on an interface member it implements for
    /// <paramref name="owner"/> (the type the value has, which may take the interface on after a base declared the property):
    /// a mark on an abstract base's or an interface's member holds for every implementation, whatever it says.
    /// </summary>
    private static bool Marked(System.Reflection.ICustomAttributeProvider? member, Type? owner, Type mark)
    {
        if (member is not System.Reflection.PropertyInfo property)
        {
            return member?.IsDefined(mark, inherit: false) == true;
        }
        // Attribute.IsDefined walks the overridden properties; PropertyInfo.IsDefined ignores inherit.
        if (Attribute.IsDefined(property, mark, inherit: true))
        {
            return true;
        }
        if (owner is null || owner.IsInterface || owner.IsArray || property.GetMethod is not { } getter)
        {
            return false;
        }
        // The getter the value's own type runs for this member: an interface's, mapped to its implementation; a base's, to its
        // override (by its virtual slot: a member of the same name that hides it is another member).
        var runs = getter;
        if (property.DeclaringType is { IsInterface: true } through && through.IsAssignableFrom(owner))
        {
            var map = owner.GetInterfaceMap(through);
            var at = Array.FindIndex(map.InterfaceMethods, m => Same(m, getter));
            if (at >= 0)
            {
                runs = map.TargetMethods[at];
            }
        }
        else if (owner != property.DeclaringType && getter.IsVirtual
            && owner.GetProperties(Everything).Where(p => p.Name == property.Name && p.GetIndexParameters().Length == 0
                    && p.GetMethod is { } g && Same(g.GetBaseDefinition(), getter.GetBaseDefinition()))
                .OrderByDescending(p => Depth(p.DeclaringType)).FirstOrDefault() is { GetMethod: { } own })
        {
            runs = own;
        }
        // Marked where it's implemented, or on any interface the same implementation serves (a sibling's mark holds too).
        if (owner.GetProperties(Everything).FirstOrDefault(p => p.GetMethod is { } g && Same(g, runs)) is { } implementation
            && Attribute.IsDefined(implementation, mark, inherit: true))
        {
            return true;
        }
        foreach (var contract in owner.GetInterfaces())
        {
            var map = owner.GetInterfaceMap(contract);
            for (var i = 0; i < map.TargetMethods.Length; i++)
            {
                if (Same(map.TargetMethods[i], runs)
                    && contract.GetProperties().FirstOrDefault(p => p.GetMethod is { } g && Same(g, map.InterfaceMethods[i])) is { } declared
                    && declared.IsDefined(mark, inherit: false))
                {
                    return true;
                }
            }
        }
        return false;
    }

    private const System.Reflection.BindingFlags Everything =
        System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic;

    private static bool Same(System.Reflection.MethodInfo a, System.Reflection.MethodInfo b) => a.MetadataToken == b.MetadataToken && a.Module == b.Module;

    private static int Depth(Type? type)
    {
        var depth = 0;
        for (var t = type; t is not null; t = t.BaseType)
        {
            depth++;
        }
        return depth;
    }

    /// <summary>Never written: a bare <c>[JsonIgnore]</c>, or one whose condition is <c>Always</c>.</summary>
    private static bool Ignored(System.Text.Json.Serialization.Metadata.JsonPropertyInfo property) =>
        property.AttributeProvider?.GetCustomAttributes(typeof(JsonIgnoreAttribute), inherit: false).OfType<JsonIgnoreAttribute>()
            .Any(a => a.Condition == JsonIgnoreCondition.Always) == true;

    private static string? Find(System.Text.Json.Serialization.Metadata.JsonTypeInfo info, JsonSerializerOptions json, HashSet<Type> seen, bool personal)
    {
        if (!seen.Add(info.Type))
        {
            return null;
        }
        if (Nullable.GetUnderlyingType(info.Type) is { } underlying)
        {
            return Find(json.GetTypeInfo(underlying), json, seen, personal);
        }
        // Written whole by a converter: what its type carries is all there is to go by.
        if (info.Kind == JsonTypeInfoKind.None && CarriedMark(info.Type) is { } carried && (personal || carried == "[secret]"))
        {
            return info.Type.Name;
        }
        if (info.ElementType is { } element)
        {
            return Find(json.GetTypeInfo(element), json, seen, personal);
        }
        // A declared polymorphic base may arrive as any of its derived types: each is searched as well.
        foreach (var derived in info.PolymorphismOptions?.DerivedTypes ?? [])
        {
            if (Find(json.GetTypeInfo(derived.DerivedType), json, seen, personal) is { } inDerived)
            {
                return inDerived;
            }
        }
        foreach (var property in (info.Kind == System.Text.Json.Serialization.Metadata.JsonTypeInfoKind.Object ? info.Properties : []).Where(p => !Ignored(p)))
        {
            if (Marked(property.AttributeProvider, info.Type, typeof(SecretAttribute))
                || (personal && Marked(property.AttributeProvider, info.Type, typeof(PersonalAttribute))))
            {
                return property.Name;
            }
            // A member whose value's own type may mark it at run time (behind an interface, or virtual) can't be told from here.
            if (personal && MayMarkAtRunTime(info, property))
            {
                return property.Name;
            }
            if (Find(json.GetTypeInfo(property.PropertyType), json, seen, personal) is { } nested)
            {
                return $"{property.Name}.{nested}";
            }
        }
        return null;
    }
}
