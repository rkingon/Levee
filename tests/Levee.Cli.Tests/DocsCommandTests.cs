using Levee.Cli;

namespace Levee.Cli.Tests;

/// <summary>
/// The tool ships the pages an app reads, so the brief's every pointer is followed from the pinned version, by the CLI,
/// never through the site's HTML or one file too large for an agent's context.
/// </summary>
public sealed class DocsCommandTests
{
    [Fact]
    public void Every_page_an_app_reads_ships_in_the_tool()
    {
        using var manifest = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(BriefTests.Repo, "docs", "sidebar.json")));
        var read = manifest.RootElement.GetProperty("sections").EnumerateArray()
            .Where(s => s.GetProperty("label").GetString() != "Decisions")
            .SelectMany(s => s.GetProperty("pages").EnumerateArray().Select(p => p.GetString()!))
            .Where(slug => slug != "rules");

        Assert.Equal(read, Docs.Pages.Select(p => p.Slug));
        Assert.All(Docs.Pages, p => Assert.Equal(
            File.ReadAllText(Path.Combine(BriefTests.Repo, "docs", p.Slug + ".md")).ReplaceLineEndings("\n").Split('\n')[0],
            $"# {p.Title}"));
    }

    [Theory]
    [InlineData("jobs#steps", "### Steps")]
    [InlineData("jobs.md#steps", "### Steps")]
    [InlineData("../jobs.md#steps", "### Steps")]
    [InlineData("docs/jobs.md#Steps", "### Steps")]
    [InlineData("https://rkingon.github.io/Levee/jobs/#steps", "### Steps")]
    [InlineData("https://rkingon.github.io/Levee/v/0.0.1-alpha.6/jobs/#steps", "### Steps")]
    [InlineData("api", "# API")]
    [InlineData("reference/api", "# API")]
    [InlineData("rules.md#levee004-only-the-dispatcher-saves-and-commits", "## LEVEE004: Only the dispatcher saves and commits")]
    public void A_page_or_section_is_read_as_a_link_names_it(string target, string first)
    {
        Assert.StartsWith(first + "\n", Docs.Read(target), StringComparison.Ordinal);
    }

    [Fact]
    public void A_section_runs_to_the_next_heading_at_its_level_past_code_that_looks_like_one()
    {
        const string Page = "# Title\n\n## One\n\ntext\n\n```sh\n# a comment, not a heading\n```\n\n### Nested\n\nmore\n\n## Two\n\nlast\n";

        Assert.Equal("## One\n\ntext\n\n```sh\n# a comment, not a heading\n```\n\n### Nested\n\nmore\n", Docs.Section(Page, "one"));
        Assert.Equal("### Nested\n\nmore\n", Docs.Section(Page, "Nested"));
        Assert.Equal("## Two\n\nlast\n", Docs.Section(Page, "two"));
        Assert.Null(Docs.Section(Page, "three"));
        Assert.Equal("### One\n\n```sh\n# a comment, not a heading\n```", Docs.Demote("# One\n\n```sh\n# a comment, not a heading\n```", 2));
    }

    [Fact]
    public void A_page_or_heading_that_isnt_there_says_how_to_find_one()
    {
        Assert.Contains("dotnet levee docs lists them", Assert.Throws<CliException>(() => Docs.Read("cron")).Message, StringComparison.Ordinal);
        var heading = Assert.Throws<CliException>(() => Docs.Read("jobs#nightly-work")).Message;
        Assert.Contains("jobs has no heading nightly-work. Its headings: Levee decides, You write", heading, StringComparison.Ordinal);
        Assert.Contains("dotnet levee explain", Assert.Throws<CliException>(() => Docs.Read("rules")).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Pages_carry_none_of_the_docs_tooling_markers()
    {
        Assert.All(Docs.Pages, p => Assert.DoesNotContain("<!-- snippet:", p.Markdown, StringComparison.Ordinal));
        Assert.All(Docs.Pages, p => Assert.DoesNotContain("<!-- end-snippet", p.Markdown, StringComparison.Ordinal));
        Assert.All(Docs.Pages, p => Assert.DoesNotContain("<!-- generated from", p.Markdown, StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_contents_list_every_page_and_how_to_read_one()
    {
        using var output = new StringWriter();

        var code = await Levee.Cli.Cli.RunAsync(["docs"], output, TextWriter.Null, Path.GetTempPath(), ct: TestContext.Current.CancellationToken);

        Assert.Equal(0, code);
        Assert.Contains("`dotnet levee docs <page>#<heading>`", output.ToString(), StringComparison.Ordinal);
        Assert.All(Docs.Pages, p => Assert.Contains($"\n- `{p.Slug}`: {p.Title}. ", output.ToString(), StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_brief_holds_what_every_need_sits_in_and_stays_within_one_read()
    {
        using var output = new StringWriter();
        await Levee.Cli.Cli.RunAsync(["brief"], output, TextWriter.Null, Path.GetTempPath(), ct: TestContext.Current.CancellationToken);
        var brief = output.ToString();

        foreach (var heading in new[] { "### The shape of an app", "#### Roles", "### Postgres & RLS: Per operation", "### Failures: Every kind of failure", "### Error codes" })
        {
            Assert.Contains($"\n{heading}\n", brief, StringComparison.Ordinal);
        }
        Assert.Contains("| `internal` | Internal | 500 | unless it repeats |", brief, StringComparison.Ordinal);
        // An agent's whole context is the budget: llms-full.txt, every page in one file, was too large to read, so the brief
        // stays a read that leaves room to work, its depth a docs section away. About 4 characters a token; a release's new
        // shapes take their room from the headroom, not from what the brief already says.
        Assert.InRange(brief.Length, 0, 100_000);
    }
}
