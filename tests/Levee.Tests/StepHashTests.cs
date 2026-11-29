using System.Text.Json;
using System.Text.Json.Serialization;

namespace Levee.Tests;

/// <summary>
/// A process's step's write is keyed by what it is: an equal value however it was written, and a nullable member a later
/// release added, is the same write; another value, a default included, is another.
/// </summary>
public sealed class StepHashTests
{
    public sealed record Before(decimal Amount, double Ratio, DateTimeOffset At, string Text);

    // The same operation after a deploy that added a nullable member.
    public sealed record After(decimal Amount, double Ratio, DateTimeOffset At, string Text, string? Memo = null, int? Limit = null);

    // After a deploy that added a member with a value for its default.
    public sealed record Retried(decimal Amount, double Ratio, DateTimeOffset At, string Text, int Retries = 3);

    public sealed record Sized(int Size);

    // The same operation after a deploy that gave Size a default.
    public sealed record SizedByDefault(int Size = 1);

    public sealed record Priced(Dictionary<decimal, string> Prices, Dictionary<DateTimeOffset, string> Due);

    [ValueObject(typeof(decimal)), JsonConverter(typeof(MoneyJson))]
    public readonly record struct Money(decimal Value);

    public sealed class MoneyJson : JsonConverter<Money>
    {
        public override Money Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) => new(reader.GetDecimal());

        public override void Write(Utf8JsonWriter writer, Money value, JsonSerializerOptions options) => writer.WriteNumberValue(value.Value);
    }

    public sealed record Charged(Money Total);

    private static readonly WorkScope Scope = new("acme", ReadOnly: false);

    private static string Of(object input) => Convert.ToHexString(Dispatcher.StepHash(Scope, input, input.GetType()));

    private static readonly DateTimeOffset Noon = new(2026, 11, 29, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void The_same_value_written_another_way_is_the_same_write()
    {
        var first = Of(new Before(1.0m, 0.0, Noon, "a"));

        Assert.Equal(first, Of(new Before(1.00m, -0.0, Noon.ToOffset(TimeSpan.FromHours(-7)), "a")));
    }

    [Fact]
    public void A_dictionarys_keys_are_keyed_by_their_values_too()
    {
        Assert.Equal(Of(new Priced(new() { [1.0m] = "a" }, new() { [Noon] = "b" })),
            Of(new Priced(new() { [1.00m] = "a" }, new() { [Noon.ToOffset(TimeSpan.FromHours(3))] = "b" })));
        Assert.NotEqual(Of(new Priced(new() { [1.0m] = "a" }, new() { [Noon] = "b" })),
            Of(new Priced(new() { [2.0m] = "a" }, new() { [Noon] = "b" })));
    }

    [Fact]
    public void A_number_a_value_objects_own_converter_writes_is_keyed_by_its_value()
    {
        Assert.Equal(Of(new Charged(new Money(1.0m))), Of(new Charged(new Money(1.00m))));
        Assert.NotEqual(Of(new Charged(new Money(1.0m))), Of(new Charged(new Money(1.1m))));
    }

    [Fact]
    public void A_nullable_member_added_since_is_the_same_write()
    {
        var before = Of(new Before(1.0m, 0.5, Noon, "a"));

        Assert.Equal(before, Of(new After(1.0m, 0.5, Noon, "a")));
        Assert.NotEqual(before, Of(new After(1.0m, 0.5, Noon, "a", Memo: "note")));
    }

    [Fact]
    public void A_default_is_a_value_like_any_other()
    {
        // A member added with a value for its default changes the write: levee diff calls it breaking for what a process sends.
        Assert.NotEqual(Of(new Before(1.0m, 0.5, Noon, "a")), Of(new Retried(1.0m, 0.5, Noon, "a")));
        // A default given to a member: the same value is the same write, and another value another, whatever the default.
        Assert.Equal(Of(new Sized(1)), Of(new SizedByDefault(1)));
        Assert.NotEqual(Of(new Sized(0)), Of(new SizedByDefault()));
    }

    [Theory]
    [InlineData(2.0, 0.5, 0, "a")]
    [InlineData(1.0, 0.25, 0, "a")]
    [InlineData(1.0, 0.5, 1, "a")]
    [InlineData(1.0, 0.5, 0, "b")]
    public void Another_value_is_another_write(double amount, double ratio, int seconds, string text) =>
        Assert.NotEqual(Of(new Before(1.0m, 0.5, Noon, "a")), Of(new Before((decimal)amount, ratio, Noon.AddSeconds(seconds), text)));
}
