namespace Levee.Tests;

/// <summary>
/// A process's step's write is keyed by what it is: an equal value however it was written, and a member a later release added
/// with its default, is the same write; another value is another.
/// </summary>
public sealed class StepHashTests
{
    public sealed record Before(decimal Amount, double Ratio, DateTimeOffset At, string Text);

    // The same operation after a deploy that added members, each with its default.
    public sealed record After(decimal Amount, double Ratio, DateTimeOffset At, string Text, string? Memo = null, int Retries = 3, bool Urgent = false,
        int? Limit = null);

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
    public void A_member_added_since_with_its_default_is_the_same_write()
    {
        var before = Of(new Before(1.0m, 0.5, Noon, "a"));

        Assert.Equal(before, Of(new After(1.0m, 0.5, Noon, "a")));
        Assert.Equal(before, Of(new After(1.0m, 0.5, Noon, "a", Memo: null, Retries: 3, Urgent: false, Limit: null)));
        Assert.NotEqual(before, Of(new After(1.0m, 0.5, Noon, "a", Retries: 4)));
    }

    [Theory]
    [InlineData(2.0, 0.5, 0, "a")]
    [InlineData(1.0, 0.25, 0, "a")]
    [InlineData(1.0, 0.5, 1, "a")]
    [InlineData(1.0, 0.5, 0, "b")]
    public void Another_value_is_another_write(double amount, double ratio, int seconds, string text) =>
        Assert.NotEqual(Of(new Before(1.0m, 0.5, Noon, "a")), Of(new Before((decimal)amount, ratio, Noon.AddSeconds(seconds), text)));
}
