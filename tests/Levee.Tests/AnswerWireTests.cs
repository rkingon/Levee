using System.Text.Json;
using System.Text.Json.Serialization;

namespace Levee.Tests;

/// <summary>
/// The wire's two sides: what's sent is held strictly (<see cref="LeveeJson.Options"/>), and what's answered is read
/// tolerantly of a member the reader doesn't know (<see cref="LeveeJson.Answers"/>), but of nothing else.
/// </summary>
public sealed class AnswerWireTests
{
    public sealed record View(string Said, int Count = 0);

    public enum Size { Small, Large }

    public sealed record Sized(Size Size);

    [JsonDerivedType(typeof(Card), "card")]
    public abstract record Pay;

    public sealed record Card(string Last4) : Pay;

    public sealed record Paid(Pay Pay);

    [Fact]
    public void An_answers_member_the_reader_doesnt_know_is_skipped_and_one_sent_is_refused()
    {
        const string Later = """{"said":"hi","count":1,"mood":"glad"}""";

        Assert.Equal(new View("hi", 1), JsonSerializer.Deserialize<View>(Later, LeveeJson.Answers));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<View>(Later, LeveeJson.Options));
    }

    [Fact]
    public void An_answer_is_still_held_to_the_members_its_reader_requires_and_to_their_nullability()
    {
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<View>("""{"spoken":"hi"}""", LeveeJson.Answers));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<View>("""{"said":null}""", LeveeJson.Answers));
        Assert.Equal(new View("hi"), JsonSerializer.Deserialize<View>("""{"said":"hi"}""", LeveeJson.Answers));
    }

    [Fact]
    public void A_value_the_reader_cant_name_is_still_refused()
    {
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<Sized>("""{"size":"huge"}""", LeveeJson.Answers));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<Paid>("""{"pay":{"$type":"cash"}}""", LeveeJson.Answers));
        Assert.IsType<Card>(JsonSerializer.Deserialize<Paid>("""{"pay":{"$type":"card","last4":"1234","brand":"visa"}}""", LeveeJson.Answers)!.Pay);
    }
}
