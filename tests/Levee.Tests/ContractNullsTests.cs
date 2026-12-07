using System.Text.Json;
using Levee.Generated;

namespace Levee.Tests;

[Operation("probe.names", "member", Platform = true, Summary = "Lists names, none of them null.")]
public sealed record ListNames(IReadOnlyList<string> Of, IReadOnlyList<string?> Maybe, IReadOnlyDictionary<string, string> Named, NullsTests.Box<string> Boxed,
    NullsTests.Box<string?> Open, NullsTests.Box<int> Counted, NullsTests.ClassBox<string> Classed, NullsTests.Page<string> Paged) : IOperation<IReadOnlyList<string>>;

[Operation("probe.maybe_names", "member", Platform = true, Summary = "Lists names, any of them null.")]
public sealed record ListMaybeNames : IOperation<IReadOnlyList<string?>>;

[Operation("probe.boxed_choice", "member", Platform = true, Summary = "Takes a choice whose case boxes a name.")]
public sealed record BoxedChoice(NullsTests.Shape Shape) : IOperation<Unit>;

internal sealed class BoxedChoiceHandler : IOperationHandler<BoxedChoice, Unit>
{
    public Task<Result<Unit>> HandleAsync(BoxedChoice operation, OperationContext context, CancellationToken ct) => Task.FromResult<Result<Unit>>(Unit.Value);
}

internal sealed class ListNamesHandler : IOperationHandler<ListNames, IReadOnlyList<string>>
{
    public Task<Result<IReadOnlyList<string>>> HandleAsync(ListNames operation, OperationContext context, CancellationToken ct) =>
        Task.FromResult(Result<IReadOnlyList<string>>.Success(operation.Of));
}

internal sealed class ListMaybeNamesHandler : IOperationHandler<ListMaybeNames, IReadOnlyList<string?>>
{
    public Task<Result<IReadOnlyList<string?>>> HandleAsync(ListMaybeNames operation, OperationContext context, CancellationToken ct) =>
        Task.FromResult(Result<IReadOnlyList<string?>>.Success([null]));
}

/// <summary>
/// The contract wire holds null to the contract at every depth: a list's items, a map's values and a generic record's
/// members typed by its parameter, which System.Text.Json reads as taking null whatever the declaration says.
/// </summary>
public sealed class NullsTests
{
    public sealed record Box<T>(T Item);

    public sealed record ClassBox<T>(T Item)
        where T : class;

    public sealed record Page<T>(IReadOnlyList<T> Items);

    [System.Text.Json.Serialization.JsonDerivedType(typeof(Boxed), "boxed")]
    public abstract record Shape;

    public sealed record Boxed(Box<string> Box) : Shape;

    private static OperationDescriptor Names => LeveeComposition.Catalog.Find(typeof(ListNames))!;

    private const string Whole = """
        {"of":["a"],"maybe":[null],"named":{"k":"v"},"boxed":{"item":"x"},"open":{"item":null},"counted":{"item":1},"classed":{"item":"y"},"paged":{"items":["z"]}}
        """;

    private static JsonElement With(string member, string json)
    {
        var whole = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(Whole)!;
        whole[member] = JsonDocument.Parse(json).RootElement;
        return JsonSerializer.SerializeToElement(whole);
    }

    [Fact]
    public void An_input_takes_null_only_where_its_contract_does_at_every_depth()
    {
        Assert.True(ContractWire.ReadInput(Names, JsonDocument.Parse(Whole).RootElement).IsSuccess);

        foreach (var (member, json, path) in new[]
        {
            ("of", "[\"a\",null]", "$.of[1]"),
            ("named", "{\"k\":null}", "$.named['k']"),
            ("boxed", "{\"item\":null}", "$.boxed.item"),
            ("paged", "{\"items\":[null]}", "$.paged.items[0]"),
        })
        {
            var refused = ContractWire.ReadInput(Names, With(member, json));
            Assert.False(refused.IsSuccess, member);
            Assert.Equal(LeveeErrors.InvalidInput, refused.Error.Code);
            Assert.Equal(path, Assert.Single(refused.Error.Fields!).Key);
        }
    }

    [Fact]
    public void A_parameter_held_to_not_null_or_a_value_takes_none_whatever_its_argument_and_one_declared_nullable_takes_it()
    {
        Assert.False(ContractWire.ReadInput(Names, With("classed", "{\"item\":null}")).IsSuccess);
        Assert.False(ContractWire.ReadInput(Names, With("counted", "{\"item\":null}")).IsSuccess);
        Assert.True(ContractWire.ReadInput(Names, With("maybe", "[null,\"a\"]")).IsSuccess);
        Assert.True(ContractWire.ReadInput(Names, With("open", "{\"item\":null}")).IsSuccess);
    }

    [Fact]
    public void A_result_carries_where_it_takes_null_below_its_own_place_from_the_generator()
    {
        Assert.Equal("!<!>", Names.ResultNulls.ToString());
        Assert.Equal("!<?>", LeveeComposition.Catalog.Find(typeof(ListMaybeNames))!.ResultNulls.ToString());

        var bug = Assert.Throws<InvalidOperationException>(() => ContractWire.WriteResult(Names, new List<string?> { "a", null }));
        Assert.Contains("probe.names answered null at $[1]", bug.Message, StringComparison.Ordinal);
        var unread = ContractWire.ReadResult(Names, JsonDocument.Parse("[\"a\",null]").RootElement, m => Error.Unavailable("platform.unreachable", m));
        Assert.Contains("answered with null at $[1]", unread.Error!.Message, StringComparison.Ordinal);
        Assert.True(ContractWire.ReadResult(LeveeComposition.Catalog.Find(typeof(ListMaybeNames))!, JsonDocument.Parse("[\"a\",null]").RootElement,
            m => Error.Unavailable("platform.unreachable", m)).IsSuccess);
    }

    /// <summary>Every schema says what the wire holds: an item, a value or a parameter's member takes null exactly where the contract does.</summary>
    [Fact]
    public void A_schema_takes_null_where_the_wire_does_at_every_depth()
    {
        var input = LeveeJson.Schema(typeof(ListNames), LeveeJson.Options)["properties"]!;
        string Of(System.Text.Json.Nodes.JsonNode node) => node["type"]!.ToJsonString();

        Assert.Equal("\"string\"", Of(input["of"]!["items"]!));
        Assert.Equal("[\"string\",\"null\"]", Of(input["maybe"]!["items"]!));
        Assert.Equal("\"string\"", Of(input["named"]!["additionalProperties"]!));
        Assert.Equal("\"string\"", Of(input["boxed"]!["properties"]!["item"]!));
        Assert.Equal("[\"string\",\"null\"]", Of(input["open"]!["properties"]!["item"]!));
        Assert.Equal("\"string\"", Of(input["paged"]!["properties"]!["items"]!["items"]!));
        Assert.Equal("[\"string\",\"null\"]", Of(LeveeJson.AnswerSchema(typeof(IReadOnlyList<string?>), LeveeJson.Options,
            LeveeComposition.Catalog.Find(typeof(ListMaybeNames))!.ResultNulls)["items"]!));
    }

    /// <summary>A choice's case is held as its record is, in the wire and in its schema.</summary>
    [Fact]
    public void A_choices_case_takes_null_where_its_record_does()
    {
        var boxed = LeveeComposition.Catalog.Find(typeof(BoxedChoice))!;

        Assert.False(ContractWire.ReadInput(boxed, JsonDocument.Parse("""{"shape":{"$type":"boxed","box":{"item":null}}}""").RootElement).IsSuccess);
        var schema = LeveeJson.Schema(typeof(BoxedChoice), LeveeJson.Options)["properties"]!["shape"]!.ToJsonString();
        Assert.Contains("\"item\":{\"type\":\"string\"}", schema, StringComparison.Ordinal);
    }
}
