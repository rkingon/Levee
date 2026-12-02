using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Levee.Tests;

[JsonConverter(typeof(ZipJson))]
[ValueObject(typeof(string), Pattern = "^[0-9]{5}$")]
public readonly record struct Zip(string Value);

public sealed class ZipJson : JsonConverter<Zip>
{
    public override Zip Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) => new(reader.GetString()!);

    public override void Write(Utf8JsonWriter writer, Zip value, JsonSerializerOptions options) => writer.WriteStringValue(value.Value);
}

public sealed record FindHomes([property: Description("The area's five-digit zip.")] Zip Area, Zip? Near, string Text,
    [property: Description("Where they were born.")] Zip? Born = null, Plate? Plate = null);

[JsonConverter(typeof(PlateJson))]
[ValueObject(typeof(string))]
public sealed record Plate(string Value);

public sealed class PlateJson : JsonConverter<Plate>
{
    public override Plate Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) => new(reader.GetString()!);

    public override void Write(Utf8JsonWriter writer, Plate value, JsonSerializerOptions options) => writer.WriteStringValue(value.Value);
}

public sealed class ValueObjectSchemaTests
{
    [Fact]
    public void A_value_object_is_shown_as_what_its_converter_writes_with_its_description()
    {
        var properties = LeveeJson.Schema(typeof(FindHomes))["properties"]!;

        Assert.Equal(("string", "^[0-9]{5}$", "The area's five-digit zip."), (properties["area"]!["type"]!.GetValue<string>(),
            properties["area"]!["pattern"]!.GetValue<string>(), properties["area"]!["description"]!.GetValue<string>()));
        Assert.Equal("""["string","null"]""", properties["near"]!["type"]!.ToJsonString());
        Assert.Equal("string", properties["text"]!["type"]!.GetValue<string>());
        Assert.Equal("""["string","null"]""", properties["born"]!["type"]!.ToJsonString());
        Assert.Equal("Where they were born.", properties["born"]!["description"]!.GetValue<string>());
        // A nullable reference the serializer writes as null: its schema says so.
        Assert.Equal("""["string","null"]""", properties["plate"]!["type"]!.ToJsonString());
    }

    [ValueObject(typeof(int)), JsonConverter(typeof(QuantityJson))]
    public readonly record struct Quantity(int Value);

    public sealed class QuantityJson : JsonConverter<Quantity>
    {
        public override Quantity Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) => new(reader.GetInt32());
        public override void Write(Utf8JsonWriter writer, Quantity value, JsonSerializerOptions options) => writer.WriteNumberValue(value.Value);
    }

    public sealed record Basket(Quantity? Count);

    [Fact]
    public void Nullable_numeric_value_objects_publish_the_null_the_wire_emits()
    {
        var wire = JsonSerializer.Serialize(new Basket(null), LeveeJson.Options);
        Assert.Equal("""{"count":null}""", wire);
        Assert.Null(JsonSerializer.Deserialize<Basket>(wire, LeveeJson.Options)!.Count);
        var schema = LeveeJson.Schema(typeof(Basket))["properties"]!["count"]!;
        Assert.True(schema["type"] is JsonArray kinds && kinds.Any(k => k?.GetValue<string>() == "null"), schema.ToJsonString());
    }
}

public sealed class OptionsConverterTests
{
    private sealed class Loud : JsonConverter<string>
    {
        public override string Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) => reader.GetString()!.ToLowerInvariant();

        public override void Write(Utf8JsonWriter writer, string value, JsonSerializerOptions options) => writer.WriteStringValue(value.ToUpperInvariant());
    }

    [Fact]
    public void The_contract_wire_is_one_and_closed()
    {
        Assert.True(LeveeJson.Options.IsReadOnly);
        Assert.Throws<InvalidOperationException>(() => LeveeJson.Options.Converters.Add(new Loud()));
        Assert.Null(typeof(LeveeJson).GetMethod("Create", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static));
        Assert.Null(typeof(LeveeOptions).GetProperty("Json"));
    }
}

[JsonConverter(typeof(AnythingJson))]
[ValueObject(typeof(string))]
public sealed record Note(string Text);

/// <summary>Takes whatever JSON it's given, as a careless converter would.</summary>
public sealed class AnythingJson : JsonConverter<Note>
{
    public override Note Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        using var document = JsonDocument.ParseValue(ref reader);
        return new(document.RootElement.GetRawText());
    }

    public override void Write(Utf8JsonWriter writer, Note value, JsonSerializerOptions options) => writer.WriteStringValue(value.Text);
}

public sealed record Noted(Note Body);

public sealed class ValueObjectWireTests
{
    [Fact]
    public void A_value_objects_converter_is_handed_only_what_its_schema_promises()
    {
        Assert.Equal("\"hi\"", JsonSerializer.Deserialize<Noted>("""{"body":"hi"}""", LeveeJson.Options)!.Body.Text);
        var refused = Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<Noted>("""{"body":{"anything":1}}""", LeveeJson.Options));
        Assert.Contains("Note is written as String, not StartObject", refused.Message, StringComparison.Ordinal);
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<Noted>("""{"body":42}""", LeveeJson.Options));
    }

    [ValueObject(typeof(int)), JsonConverter(typeof(CountConverter))]
    public readonly record struct Count(int Value);
    public sealed class CountConverter : JsonConverter<Count>
    {
        public override Count Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            new(JsonSerializer.Deserialize<int>(ref reader, options));
        public override void Write(Utf8JsonWriter writer, Count value, JsonSerializerOptions options) =>
            JsonSerializer.Serialize(writer, value.Value, options);
    }

    [Fact]
    public void An_accepted_number_handling_configuration_round_trips_a_numeric_value_object()
    {
        // Rejected before use: number handling is the wire's, strict both ways.
        var json = JsonSerializer.Serialize(new Count(42), LeveeJson.Options);
        Assert.Equal("42", json);
        Assert.Equal(new Count(42), JsonSerializer.Deserialize<Count>(json, LeveeJson.Options));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<Count>("\"42\"", LeveeJson.Options));
    }

    [ValueObject(typeof(string)), JsonConverter(typeof(ProductCodeConverter))]
    public readonly record struct ProductCode(string Text);
    public sealed class ProductCodeConverter : JsonConverter<ProductCode>
    {
        public override ProductCode Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) => new(reader.GetString()!);
        public override void Write(Utf8JsonWriter writer, ProductCode value, JsonSerializerOptions options) => writer.WriteStringValue(value.Text);
        public override ProductCode ReadAsPropertyName(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) => new(reader.GetString()!);
        public override void WriteAsPropertyName(Utf8JsonWriter writer, ProductCode value, JsonSerializerOptions options) => writer.WritePropertyName(value.Text);
    }

    [Fact]
    public void A_string_value_objects_dictionary_key_converter_is_preserved()
    {
        var quantities = new Dictionary<ProductCode, int> { [new("BOX")] = 2 };
        var expected = JsonSerializer.Serialize(quantities);
        Assert.Equal("""{"BOX":2}""", expected);
        Assert.Equal(expected, JsonSerializer.Serialize(quantities, LeveeJson.Options));
        Assert.Equal(2, JsonSerializer.Deserialize<Dictionary<ProductCode, int>>(expected, LeveeJson.Options)![new("BOX")]);
    }
}

[JsonConverter(typeof(BlobJson))]
[ValueObject(typeof(JsonElement))]
public sealed record Blob(string Raw);

public sealed class BlobJson : JsonConverter<Blob>
{
    public override Blob Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) => new(JsonDocument.ParseValue(ref reader).RootElement.GetRawText());

    public override void Write(Utf8JsonWriter writer, Blob value, JsonSerializerOptions options) => writer.WriteRawValue(value.Raw);
}

public sealed record Blobbed(Blob Body);

public sealed class ValueObjectScalarTests
{
    [Fact]
    public void A_value_object_is_one_json_scalar()
    {
        var refused = Assert.ThrowsAny<InvalidOperationException>(() => JsonSerializer.Deserialize<Blobbed>("""{"body":{"anything":1}}""", LeveeJson.Options));
        Assert.Contains("isn't one JSON value", refused.Message, StringComparison.Ordinal);
        Assert.ThrowsAny<InvalidOperationException>(() => LeveeJson.Schema(typeof(Blobbed)));
    }
}
