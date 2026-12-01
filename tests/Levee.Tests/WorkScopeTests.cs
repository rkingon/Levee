namespace Levee.Tests;

public sealed class WorkScopeTests
{
    [Theory]
    [InlineData("acme:live", "acme", "live")]
    [InlineData("acme:test:eu", "acme", "test:eu")]
    [InlineData("acme", "acme", null)]
    [InlineData(null, null, null)]
    public void A_keys_parts_are_read_as_the_database_splits_them(string? key, string? partition, string? subscope) =>
        Assert.Equal((partition, subscope), (new WorkScope(key, ReadOnly: true).Partition, new WorkScope(key, ReadOnly: true).Subscope));

    [Fact]
    public void A_key_is_made_of_its_parts_and_a_partition_holding_the_separator_is_refused()
    {
        Assert.Equal("acme:live", WorkScope.Partitioned("acme", "live"));
        Assert.Throws<ArgumentException>(() => WorkScope.Partitioned("acme:eu", "live"));
        Assert.Throws<ArgumentException>(() => WorkScope.Partitioned("acme", " "));
    }
}
