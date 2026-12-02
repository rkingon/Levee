using System.Text.Json.Nodes;

namespace Levee.Tests;

public sealed class SchemaTests
{
    [Fact]
    public void A_value_its_own_converter_writes_shows_what_it_declares()
    {
        var schema = LeveeJson.Schema(typeof(Mailing));

        Assert.Equal("string", schema["properties"]!["to"]!["type"]!.GetValue<string>());
    }

    public sealed record Sized(ClosedWireTests.ParcelSize? Size);

    [Fact]
    public void An_enum_that_may_be_null_admits_null_by_its_names_too()
    {
        static bool Admits(JsonNode schema) => schema["enum"] is JsonArray names && names.Any(n => n is null);

        var schema = LeveeJson.Schema(typeof(Sized))["properties"]!["size"]!;
        Assert.True(Admits(schema), schema.ToJsonString());
        Assert.Equal(["small", "large", null], schema["enum"]!.AsArray().Select(n => n?.GetValue<string>()));
    }
}
