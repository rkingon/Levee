namespace Levee.Cli.Tests;

public sealed partial class CliTests
{
    [Fact]
    public async Task Explain_prints_a_rule_and_lists_them_all()
    {
        var (code, output, _) = await Run(_dir, "explain", "levee004");
        var (_, all, _) = await Run(_dir, "explain");
        var (unknown, _, error) = await Run(_dir, "explain", "LEVEE999");

        Assert.Equal(0, code);
        Assert.StartsWith("## LEVEE004: Only the dispatcher saves and commits", output, StringComparison.Ordinal);
        Assert.Contains("IFlush", output, StringComparison.Ordinal);
        Assert.DoesNotContain("## LEVEE005", output, StringComparison.Ordinal);
        Assert.Equal(Levee.Cli.Explain.Rules().Count, all.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length);
        Assert.Contains("LEVEE017: A Tool is a process", all, StringComparison.Ordinal);
        Assert.Equal(1, unknown);
        Assert.Contains("There's no rule LEVEE999", error, StringComparison.Ordinal);
    }
}
