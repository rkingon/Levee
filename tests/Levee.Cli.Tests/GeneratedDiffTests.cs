using System.Text.Json;

namespace Levee.Cli.Tests;

/// <summary>
/// Two versions of one contract, each compiled with Levee's generator and read as a build is, then compared: what the diff
/// sees is what the generator wrote, so a shape the generator names wrong is a change the diff can't see.
/// </summary>
public sealed class GeneratedDiffTests
{
    private static string Put(string members, string types = "") => $$"""
        using Levee;
        namespace App;
        {{types}}
        [Operation("files.put", "member", Platform = true, Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
        public sealed record Put({{members}}) : IOperation<int>;
        """;

    private static IReadOnlyList<CatalogChange> Changes(string was, string now) => CatalogDiff.Between(Generated.Catalog(was), Generated.Catalog(now));

    [Fact]
    public void A_byte_array_is_the_wires_base64_string_so_one_made_a_list_of_bytes_is_a_change_of_type()
    {
        // The wire writes the one as a string and the other as an array of numbers.
        Assert.Equal("\"AQI=\"", JsonSerializer.Serialize(new byte[] { 1, 2 }, LeveeJson.Options));
        Assert.Equal("[1,2]", JsonSerializer.Serialize(new List<byte> { 1, 2 }, LeveeJson.Options));

        var change = Assert.Single(Changes(Put("byte[] Body"), Put("List<byte> Body")));

        Assert.True(change.Breaking);
        Assert.StartsWith("input.body is list<byte>, was bytes", change.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("int[] Sizes", "List<int> Sizes")]
    [InlineData("byte[] Body", "byte[] Body")]
    [InlineData("IReadOnlyList<string> Names", "string[] Names")]
    public void Collections_the_wire_writes_alike_are_no_change(string was, string now) => Assert.Empty(Changes(Put(was), Put(now)));

    private const string Outer = "public static class Outer<T> { public sealed record Row(T Value); }";

    [Fact]
    public void A_record_nested_in_a_generic_type_is_named_with_its_holders_arguments()
    {
        var put = Assert.Single(Generated.Catalog(Put("Outer<int>.Row A, Outer<string>.Row B", Outer)));

        Assert.Equal(new RecordShape([new("value", TypeRef.Parse("int"), true)]), put.Types["App.Outer<int>.Row"], ShapeOf.Records);
        Assert.Equal(new RecordShape([new("value", TypeRef.Parse("string?"), true)]), put.Types["App.Outer<string?>.Row"], ShapeOf.Records);
    }

    [Fact]
    public void Changing_only_the_second_of_two_nested_records_from_different_holders_is_seen()
    {
        var changes = Changes(Put("Outer<int>.Row A, Outer<string>.Row B", Outer), Put("Outer<int>.Row A, Outer<long>.Row B", Outer));

        Assert.Contains(changes, c => c.Breaking && c.Message.StartsWith("input.b.value is long, was string", StringComparison.Ordinal));
        Assert.DoesNotContain(changes, c => c.Message.StartsWith("input.a", StringComparison.Ordinal));
    }

    [Fact]
    public void Distinct_shapes_of_one_generic_record_are_each_described()
    {
        var put = Assert.Single(Generated.Catalog(Put("Page<int> Numbers, Page<string> Words", "public sealed record Page<T>(IReadOnlyList<T> Items);")));

        Assert.Equal("list<int>", ((RecordShape)put.Types["App.Page<int>"]).Members.Single().Type.ToString());
        Assert.Equal("list<string?>", ((RecordShape)put.Types["App.Page<string?>"]).Members.Single().Type.ToString());
    }

    private sealed class ShapeOf : IEqualityComparer<TypeShape>
    {
        public static readonly ShapeOf Records = new();

        public bool Equals(TypeShape? x, TypeShape? y) => x is RecordShape a && y is RecordShape b && a.Members.SequenceEqual(b.Members);

        public int GetHashCode(TypeShape obj) => 0;
    }
}
