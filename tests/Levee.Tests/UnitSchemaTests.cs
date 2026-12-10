using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Levee;

namespace Levee.Tests;

[ValueObject(typeof(long)), Unit("cent"), JsonConverter(typeof(CentsJson))]
public readonly record struct Cents(long Value);

public sealed class CentsJson : JsonConverter<Cents>
{
    public override Cents Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) => new(reader.GetInt64());

    public override void Write(Utf8JsonWriter writer, Cents value, JsonSerializerOptions options) => writer.WriteNumberValue(value.Value);
}

/// <summary>What only a route reads, which the build doesn't hold to a unit: one that names nothing, one its value object contradicts.</summary>
public sealed record QuoteBody([property: Unit("USD")] Cents Fee, [property: Unit(" ")] decimal Blank);

public sealed record Quoted([property: Unit("USD")] decimal Total, Cents Fee);

[Operation("probe.price_quote", "member", Platform = true)]
public sealed record PriceQuote(
    [property: Unit("USD")] decimal Amount,
    [property: Unit("percent")] double? Rate,
    [property: Unit("USD")] IReadOnlyList<decimal> Fees,
    Cents Price,
    Cents? Tip,
    IReadOnlyList<Cents> Prices,
    [property: Unit("cent")] Cents Floor,
    [property: Unit("month")] IReadOnlyList<int> Terms,
    [property: Unit("day")] IReadOnlyList<int> Grace,
    IReadOnlyList<int> Counts,
    IReadOnlyDictionary<string, Cents> ByItem,
    IReadOnlyList<Zip> Areas,
    int Count,
    Cents? Bonus = null) : IOperation<Quoted>;

internal sealed class PriceQuoteHandler : IOperationHandler<PriceQuote, Quoted>
{
    public Task<Result<Quoted>> HandleAsync(PriceQuote operation, OperationContext context, CancellationToken ct) =>
        Task.FromResult<Result<Quoted>>(new Quoted(operation.Amount, operation.Price));
}

/// <summary>
/// A number's unit is published where its number is in every schema (<c>GET /ops</c>, OpenAPI, an MCP tool), as the generator
/// publishes it in <c>catalog.json</c>: a member's, a list's items', a value object's wherever it's carried.
/// </summary>
public sealed class UnitSchemaTests
{
    private static string? Unit(JsonNode? schema) => schema?[LeveeJson.UnitKeyword]?.GetValue<string>();

    [Fact]
    public void Each_number_carries_its_unit_where_it_is()
    {
        var quote = LeveeJson.Schema(typeof(PriceQuote))["properties"]!;

        Assert.Equal("USD", Unit(quote["amount"]));
        Assert.Equal("percent", Unit(quote["rate"]));
        Assert.Null(Unit(quote["fees"]));
        Assert.Equal("USD", Unit(quote["fees"]!["items"]));
        Assert.Equal("cent", Unit(quote["price"]));
        Assert.Equal("cent", Unit(quote["tip"]));
        Assert.Equal("cent", Unit(quote["prices"]!["items"]));
        Assert.Equal("cent", Unit(quote["floor"]));
        Assert.Equal("month", Unit(quote["terms"]!["items"]));
        Assert.Equal("day", Unit(quote["grace"]!["items"]));
        Assert.Null(Unit(quote["counts"]!["items"]));
        Assert.Equal("cent", Unit(quote["byItem"]!["additionalProperties"]));
        Assert.Null(Unit(quote["count"]));
        Assert.Equal("cent", Unit(quote["bonus"]));
    }

    /// <summary>A list or a map of value objects says what each is, as a member of one does: the exporter alone writes nothing of them.</summary>
    [Fact]
    public void A_lists_or_a_maps_value_objects_are_their_wires_scalar()
    {
        var quote = LeveeJson.Schema(typeof(PriceQuote))["properties"]!;

        Assert.Equal("integer", quote["prices"]!["items"]!["type"]!.GetValue<string>());
        Assert.Equal("integer", quote["byItem"]!["additionalProperties"]!["type"]!.GetValue<string>());
        Assert.Equal("^[0-9]{5}$", quote["areas"]!["items"]!["pattern"]!.GetValue<string>());
        Assert.Null(Unit(quote["areas"]!["items"]));
    }

    [Fact]
    public void An_answer_carries_its_units_too()
    {
        var quoted = LeveeJson.AnswerSchema(typeof(Quoted), LeveeJson.Options, nullable: false)["properties"]!;

        Assert.Equal("USD", Unit(quoted["total"]));
        Assert.Equal("cent", Unit(quoted["fee"]));
    }

    [Fact]
    public void The_schema_and_the_contract_the_generator_wrote_count_each_number_alike()
    {
        var written = typeof(UnitSchemaTests).Assembly.GetCustomAttributes<LeveeContractAttribute>().Single(c => c.Operation == typeof(PriceQuote));
        using var contract = JsonDocument.Parse(written.Contract);
        var types = contract.RootElement.GetProperty("types");
        string? TypeUnit(string type) =>
            types.TryGetProperty(type.TrimEnd('?'), out var declared) && declared.TryGetProperty("unit", out var unit) ? unit.GetString() : null;
        var counted = 0;
        foreach (var type in types.EnumerateObject().Where(t => t.Value.GetProperty("kind").GetString() == "record"))
        {
            var schema = LeveeJson.Schema(typeof(UnitSchemaTests).Assembly.GetType(type.Name, throwOnError: true)!)["properties"]!.AsObject();
            foreach (var member in type.Value.GetProperty("members").EnumerateArray())
            {
                var memberType = member.GetProperty("type").GetString()!;
                var (number, at) = memberType switch
                {
                    _ when memberType.StartsWith("list<", StringComparison.Ordinal) => (memberType[5..^1], "items"),
                    _ when memberType.StartsWith("map<string, ", StringComparison.Ordinal) => (memberType[12..^1], "additionalProperties"),
                    _ => (memberType, null),
                };
                var said = member.TryGetProperty("unit", out var unit) ? unit.GetString() : TypeUnit(number);
                var place = schema[member.GetProperty("name").GetString()!]!;
                Assert.Equal(said, Unit(at is null ? place : place[at]));
                counted += said is null ? 0 : 1;
            }
        }
        Assert.Equal(13, counted);
    }
}
