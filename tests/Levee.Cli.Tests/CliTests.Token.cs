namespace Levee.Cli.Tests;

public sealed partial class CliTests
{
    [Fact]
    public async Task Token_prints_a_Development_token_carrying_each_claim_in_order()
    {
        var (code, output, _) = await Run(_dir, "token", "sub=ada", "tenant=acme:live");

        Assert.Equal(0, code);
        Assert.Equal([new("sub", "ada"), new("tenant", "acme:live")], DevelopmentToken.Read(output.Trim()));
    }

    [Theory]
    [InlineData(new string[0], "takes the claims")]
    [InlineData(new[] { "ada" }, "'ada' isn't a claim")]
    [InlineData(new[] { "sub=ada", "sub=bob" }, "named twice")]
    public async Task Token_refuses_what_isnt_claims_each_named_once(string[] given, string said)
    {
        var (code, _, error) = await Run(_dir, ["token", .. given]);

        Assert.Equal(1, code);
        Assert.Contains(said, error, StringComparison.Ordinal);
    }
}
