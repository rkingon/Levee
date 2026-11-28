using System.Text.Json;
using System.Text.Json.Serialization;

namespace Levee.Cli.Tests;

/// <summary>
/// What the contract diff's table rests on, proved against the wire itself: each classification is what <c>LeveeJson</c>
/// does to a caller built on the published catalog, or to a job queued under it. How a caller reads an answer, tolerant of
/// a member it doesn't know, is proved where it's built: Levee.Tests' <c>AnswerWireTests</c> and <c>ClientTests</c>.
/// </summary>
public sealed class WireTests
{
    public sealed record Note(string Text, int Size = 1, string? Tag = null);

    public sealed record Tags(List<string> Names, Dictionary<string, string> ByKey);

    public sealed record Box<T>(T Item);

    public enum Size { Small, Large }

    public sealed record Sized(Size Size);

    [JsonDerivedType(typeof(Card), "card")]
    public abstract record Pay;

    public sealed record Card(string Last4) : Pay;

    public sealed record Paid(Pay Pay);

    private static T? Read<T>(string json) => JsonSerializer.Deserialize<T>(json, LeveeJson.Options);

    [Fact]
    public void A_member_the_platform_doesnt_know_is_refused_so_removing_an_input_member_breaks()
    {
        Assert.Throws<JsonException>(() => Read<Note>("""{"text":"a","size":1,"tag":null,"color":"red"}"""));
        Assert.NotNull(Read<Note>("""{"text":"a","size":1,"tag":null}"""));
    }

    [Fact]
    public void Every_member_is_written_so_a_client_sends_each_one_it_knows_and_an_answer_carries_each_one()
    {
        Assert.Equal("""{"text":"a","size":1,"tag":null}""", JsonSerializer.Serialize(new Note("a"), LeveeJson.Options));
    }

    [Fact]
    public void A_member_without_a_default_is_required_and_one_with_a_default_is_filled_in()
    {
        Assert.Throws<JsonException>(() => Read<Note>("""{"size":1}"""));
        Assert.Equal(new Note("a", 1, null), Read<Note>("""{"text":"a"}"""));
    }

    [Fact]
    public void A_member_is_held_to_its_nullability()
    {
        Assert.Throws<JsonException>(() => Read<Note>("""{"text":null}"""));
        Assert.Null(Read<Note>("""{"text":"a","tag":null}""")!.Tag);
    }

    [Fact]
    public void A_lists_items_a_maps_values_and_a_generic_records_members_take_null_whatever_they_declare()
    {
        var tags = Read<Tags>("""{"names":[null],"byKey":{"a":null}}""")!;
        Assert.Null(tags.Names[0]);
        Assert.Null(tags.ByKey["a"]);
        Assert.Null(Read<Box<string>>("""{"item":null}""")!.Item);
        // A value type is held, at any depth.
        Assert.Throws<JsonException>(() => Read<List<int>>("[null]"));
    }

    [Fact]
    public void Names_are_read_whatever_their_case_so_a_member_renamed_only_in_case_is_the_same_member()
    {
        Assert.Equal("a", Read<Note>("""{"TEXT":"a"}""")!.Text);
    }

    [Fact]
    public void An_enum_reads_only_the_names_it_has()
    {
        Assert.Equal(Size.Large, Read<Sized>("""{"size":"large"}""")!.Size);
        Assert.Throws<JsonException>(() => Read<Sized>("""{"size":"huge"}"""));
        Assert.Throws<JsonException>(() => Read<Sized>("""{"size":1}"""));
    }

    /// <summary>So an enum value renamed only in case is the same value, and two whose names differ only in case are one.</summary>
    [Fact]
    public void An_enums_name_is_read_whatever_its_case()
    {
        Assert.Equal(Size.Large, Read<Sized>("""{"size":"LARGE"}""")!.Size);
    }

    public sealed record Keyed(Dictionary<Size, int> Counts);

    /// <summary>So every value a caller reads is one the catalog lists: one name, never a combination or a number.</summary>
    [Fact]
    public void An_enum_is_one_of_its_names_and_nothing_else_either_way()
    {
        Assert.Throws<JsonException>(() => Read<Sized>("""{"size":"small, large"}"""));
        Assert.Throws<JsonException>(() => Read<Sized>("""{"size":"1"}"""));
        Assert.Throws<JsonException>(() => JsonSerializer.Serialize(new Sized((Size)3), LeveeJson.Options));
        Assert.Equal(new Dictionary<Size, int> { [Size.Large] = 2 }, Read<Keyed>("""{"counts":{"LARGE":2}}""")!.Counts);
        Assert.Throws<JsonException>(() => Read<Keyed>("""{"counts":{"small, large":2}}"""));
        Assert.Throws<JsonException>(() => JsonSerializer.Serialize(new Keyed(new() { [(Size)3] = 1 }), LeveeJson.Options));
        Assert.Equal("""{"counts":{"large":2}}""", JsonSerializer.Serialize(new Keyed(new() { [Size.Large] = 2 }), LeveeJson.Options));
    }

    [Fact]
    public void A_choice_reads_only_the_cases_it_has()
    {
        Assert.IsType<Card>(Read<Paid>("""{"pay":{"$type":"card","last4":"1234"}}""")!.Pay);
        Assert.Throws<JsonException>(() => Read<Paid>("""{"pay":{"$type":"cash"}}"""));
    }
}
