using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Serialization;

[assembly: Levee.Vocabulary(typeof(Levee.Tests.Terms))]

namespace Levee.Tests;

[JsonConverter(typeof(ZipJson))]
[ValueObject(typeof(string), Pattern = "^[0-9]{5}$")]
public readonly record struct Zip(string Value);

public sealed class ZipJson : JsonConverter<Zip>
{
    public override Zip Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) => new(reader.GetString()!);

    public override void Write(Utf8JsonWriter writer, Zip value, JsonSerializerOptions options) => writer.WriteStringValue(value.Value);
}

public sealed record NamedPerson(string GivenName, [property: Description("Their own words.")] string OwnWords, Zip Area);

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

/// <summary>This assembly's data dictionary: each term a wire name, described once.</summary>
public static class Terms
{
    [Description("Given name, e.g. 'Avery'.")]
    public const string GivenName = "givenName";

    [Description("Not this one: the member says its own.")]
    public const string OwnWords = "ownWords";
}

public sealed class ValueObjectSchemaTests
{
    [Fact]
    public void A_member_without_a_description_of_its_own_is_described_by_its_wire_names_term()
    {
        var properties = LeveeJson.Schema(typeof(NamedPerson))["properties"]!;

        Assert.Equal("Given name, e.g. 'Avery'.", properties["givenName"]!["description"]!.GetValue<string>());
        Assert.Equal("Their own words.", properties["ownWords"]!["description"]!.GetValue<string>());
        Assert.Null(properties["area"]!["description"]);
    }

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
