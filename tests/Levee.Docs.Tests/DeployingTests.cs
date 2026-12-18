using System.Text.RegularExpressions;

namespace Levee.Docs.Tests;

/// <summary>An operator upgrading reads deploying.md's Upgrading from the top: the release they're moving to comes first.</summary>
public sealed partial class DeployingTests
{
    [Fact]
    public void Upgrading_has_one_section_a_release_newest_first()
    {
        var upgrades = From().Matches(Repo.Read("docs/deploying.md")).Select(m => (Heading: m.Value, To: Version.Parse(m.Groups[1].Value))).ToList();
        var newestFirst = upgrades.OrderByDescending(u => u.To).ToList();

        Assert.True(upgrades.Count > 1, "docs/deploying.md has no \"### From <version> to <version>\" sections.");
        Assert.Equal(newestFirst.Select(u => u.Heading), upgrades.Select(u => u.Heading));
        Assert.Equal(upgrades.Count, upgrades.DistinctBy(u => u.To).Count());
    }

    [GeneratedRegex(@"^### From \S+ to (\d+\.\d+(?:\.\d+)?)$", RegexOptions.Multiline)]
    private static partial Regex From();
}
