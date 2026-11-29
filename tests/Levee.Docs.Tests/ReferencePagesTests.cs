using System.Text.RegularExpressions;

namespace Levee.Docs.Tests;

/// <summary>
/// Each reference page is what the code says, so it can't drift: rendered here and held to the committed page, which
/// <c>LEVEE_DOCS_WRITE=1</c> rewrites.
/// </summary>
public sealed partial class ReferencePagesTests
{
    [Fact]
    public void What_the_build_says_is_the_descriptors() => Repo.Holds("docs/reference/rule-messages.md", ReferencePages.RuleMessages());

    [Fact]
    public void The_needs_are_the_briefs() => Repo.Holds("docs/reference/needs.md", ReferencePages.Needs());

    [Fact]
    public void The_cli_is_the_command_table() => Repo.Holds("docs/reference/cli.md", ReferencePages.CliPage());

    [Fact]
    public void The_roles_are_the_analyzers_role_graph() => Repo.Holds("docs/reference/roles.md", ReferencePages.Roles());

    [Fact]
    public void The_error_codes_are_LeveeErrors() => Repo.Holds("docs/reference/errors.md", ReferencePages.Errors());

    [Fact]
    public void The_startup_checks_are_the_registry() => Repo.Holds("docs/reference/startup-checks.md", ReferencePages.StartupChecks());

    [Fact]
    public void The_options_are_the_options_types() => Repo.Holds("docs/reference/options.md", ReferencePages.Options());

    [Theory]
    [InlineData("README.md")]
    [InlineData("docs/quickstart.md")]
    public void The_package_table_is_each_packages_description(string page) => Repo.HoldsBlock(page, "packages", ReferencePages.PackageTable());

    [Fact]
    public void Every_rule_explained_is_one_the_build_raises_under_the_same_title()
    {
        var explained = RuleHeading().Matches(Repo.Read("docs/rules.md")).ToDictionary(m => m.Groups["id"].Value, m => m.Groups["title"].Value, StringComparer.Ordinal);
        var raised = ReferencePages.Descriptors.GroupBy(d => d.Id, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Select(d => d.Title.ToString(System.Globalization.CultureInfo.InvariantCulture)).Distinct(StringComparer.Ordinal).ToList(), StringComparer.Ordinal);

        Assert.Equal(raised.Keys.Order(StringComparer.Ordinal), explained.Keys.Order(StringComparer.Ordinal));
        Assert.All(raised, r => Assert.Equal([explained[r.Key]], r.Value));
    }

    [Fact]
    public void Every_code_of_Levees_own_declares_its_kind_and_what_it_means()
    {
        var codes = ReferencePages.Codes();

        Assert.All(codes, c => Assert.True(c.Kind is not null && !string.IsNullOrWhiteSpace(c.Means), $"{c.Name} needs [LeveeCode(kind)] and a <summary>."));
        Assert.Equal(LeveeErrors.All.Order(StringComparer.Ordinal), codes.Select(c => c.Value).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Every_startup_check_says_its_fix_and_is_raised_somewhere()
    {
        var checks = ReferencePages.Checks();
        var source = string.Concat(Directory.GetFiles(Repo.Path("src"), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Select(File.ReadAllText));

        Assert.NotEmpty(checks);
        Assert.All(checks, c => Assert.Contains(" Fix: ", c.Message, StringComparison.Ordinal));
        Assert.All(checks, c => Assert.True(source.Contains($"{c.Declared}.{c.Name}.Format(", StringComparison.Ordinal), $"{c.Declared}.{c.Name} is declared but never refuses."));
    }

    [GeneratedRegex(@"^## (?<id>LEVEE\d{3}): (?<title>.+)$", RegexOptions.Multiline)]
    private static partial Regex RuleHeading();
}
