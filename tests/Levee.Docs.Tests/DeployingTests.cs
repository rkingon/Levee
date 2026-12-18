using System.Text.RegularExpressions;

namespace Levee.Docs.Tests;

/// <summary>An operator upgrading reads deploying.md's Upgrading from the top: the release they're moving to comes first.</summary>
public sealed partial class DeployingTests
{
    [Fact]
    public void Upgrading_has_one_section_a_release_newest_first()
    {
        var headings = Repo.Read("docs/deploying.md").Split('\n').Where(l => l.StartsWith("### From ", StringComparison.Ordinal)).ToList();
        var upgrades = headings.Select(h => From().Match(h)).Where(m => m.Success).Select(m => (Heading: m.Value, To: Version.Parse(m.Groups[1].Value))).ToList();
        var newestFirst = upgrades.OrderByDescending(u => u.To).ToList();

        Assert.True(upgrades.Count > 1, "docs/deploying.md has no \"### From <version> to <version>\" sections.");
        Assert.Equal(headings, upgrades.Select(u => u.Heading));
        Assert.Equal(newestFirst.Select(u => u.Heading), upgrades.Select(u => u.Heading));
        Assert.Equal(upgrades.Count, upgrades.DistinctBy(u => u.To).Count());
    }

    [GeneratedRegex(@"^### From \d+\.\d+(?:\.\d+)? to (\d+\.\d+(?:\.\d+)?)$")]
    private static partial Regex From();
}
