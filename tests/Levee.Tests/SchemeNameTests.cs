namespace Levee.Tests;

public sealed class SchemeNameTests
{
    private static readonly Guid Row = Guid.Parse("0193a5c2-7b1e-7cc0-9d2e-4f1a2b3c4d5e");

    [Theory]
    [InlineData("acme")]
    [InlineData("0193a5c2-7b1e-7cc0-9d2e-4f1a2b3c4d5e")]
    [InlineData("org_7-b")]
    public void A_name_says_the_partition_and_the_provider_it_was_made_of(string partition)
    {
        var name = SchemeName.Of(partition, Row);

        Assert.Equal($"{partition}.{Row:D}", name);
        Assert.Equal((partition, Row), (SchemeName.PartitionOf(name), SchemeName.ProviderOf(name)));
    }

    [Theory]
    [InlineData("Acme")]
    [InlineData("acme:prod")]
    [InlineData("ac.me")]
    [InlineData("-acme")]
    [InlineData("")]
    public void A_partition_a_name_cant_carry_is_refused(string partition)
    {
        var refused = Assert.Throws<ArgumentException>(() => SchemeName.Of(partition, Row));

        Assert.Equal("partition", refused.ParamName);
    }

    [Fact]
    public void A_partition_longer_than_a_path_segment_carries_is_refused() =>
        Assert.Throws<ArgumentException>(() => SchemeName.Of(new string('a', 65), Row));

    [Theory]
    [InlineData("sso-0193")]
    [InlineData("0193a5c2-7b1e-7cc0-9d2e-4f1a2b3c4d5e")]
    [InlineData("acme.0193A5C2-7B1E-7CC0-9D2E-4F1A2B3C4D5E")]
    [InlineData("acme.{0193a5c2-7b1e-7cc0-9d2e-4f1a2b3c4d5e}")]
    [InlineData("acme.0193a5c27b1e7cc09d2e4f1a2b3c4d5e")]
    [InlineData("Acme.0193a5c2-7b1e-7cc0-9d2e-4f1a2b3c4d5e")]
    [InlineData("a.b.0193a5c2-7b1e-7cc0-9d2e-4f1a2b3c4d5e")]
    [InlineData(".0193a5c2-7b1e-7cc0-9d2e-4f1a2b3c4d5e")]
    public void A_name_not_made_by_Of_says_no_partition_or_provider(string name)
    {
        Assert.Null(SchemeName.PartitionOf(name));
        Assert.Null(SchemeName.ProviderOf(name));
    }
}
