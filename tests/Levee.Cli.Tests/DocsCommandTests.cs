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

    /// <summary>
    /// A page links a decision by its file and the site serves it at its title's anchor, which differ: either opens it.
    /// </summary>
    [Theory]
    [InlineData("decisions/a-read-only-partition.md")]
    [InlineData("../decisions/a-read-only-partition.md")]
    [InlineData("docs/decisions/a-read-only-partition")]
    [InlineData("decisions#a-partitions-rows-it-reads-and-only-the-platform-writes")]
    [InlineData("https://rkingon.github.io/Levee/decisions/#a-partitions-rows-it-reads-and-only-the-platform-writes")]
    [InlineData("https://rkingon.github.io/Levee/v/0.12.0/decisions/#a-partitions-rows-it-reads-and-only-the-platform-writes")]
    public void A_decision_is_read_as_a_page_links_it_or_as_the_site_serves_it(string target)
    {
        Assert.NotEqual("a-read-only-partition", Brief.Anchor("A partition's rows it reads and only the platform writes"));

        Assert.StartsWith("# A partition's rows it reads and only the platform writes\n\n_Built, 0.12.0._\n\nBuilt: ", Docs.Read(target), StringComparison.Ordinal);
    }

    /// <summary>
    /// Two decisions of one title, the later superseding the earlier: the site lists built before held, so its unsuffixed anchor
    /// is the one that holds now, and the other takes <c>-1</c>.
    /// </summary>
    [Fact]
    public void A_title_two_decisions_share_opens_each_at_the_anchor_the_site_gives_it()
    {
        const string Anchor = "decisions#a-vendors-connection-held-open-by-one-node-at-a-time";

        Assert.Equal(Docs.Read("decisions/a-vendors-socket-held-for-a-term.md"), Docs.Read(Anchor));
        Assert.Equal(Docs.Read("decisions/a-vendors-held-connection.md"), Docs.Read(Anchor + "-1"));
        Assert.Contains("; supersedes `decisions/a-vendors-held-connection.md`._", Docs.Read(Anchor), StringComparison.Ordinal);
    }

    /// <summary>
    /// Only the later decision's file names what it supersedes, so the earlier one, read or listed, is told of it here: whole,
    /// or partly where its own lead says what still holds.
    /// </summary>
    [Theory]
    [InlineData("a-vendors-held-connection", "Held, 0.8.0; superseded by `decisions/a-vendors-socket-held-for-a-term.md`",
        "held; superseded by `decisions/a-vendors-socket-held-for-a-term.md`")]
    [InlineData("oauth-refresh-is-two-sends", "Held, 0.0.1-alpha.6.1; partly superseded by `decisions/provider-client-credentials.md`",
        "held; partly superseded by `decisions/provider-client-credentials.md`")]
    public void A_superseded_decision_says_what_superseded_it_read_and_in_both_listings(string file, string meta, string listed)
    {
        var decision = Assert.Single(Docs.Decisions, d => d.File == file);
        var row = $"\n- `decisions/{file}.md`: {decision.Title} ({listed})\n";

        Assert.Contains($"\n\n_{meta}._\n\n", Docs.Read($"decisions/{file}.md"), StringComparison.Ordinal);
        Assert.Contains(row, Docs.Read("decisions"), StringComparison.Ordinal);
        Assert.Contains(row, Docs.Read("decisions/why-not"), StringComparison.Ordinal);
        Assert.Contains(row, Docs.Read("decisions#held-the-consumer-changes"), StringComparison.Ordinal);
    }

    [Fact]
    public void A_decision_that_moved_out_of_the_decisions_says_where_by_its_file()
    {
        Assert.Contains("moved outside the docs, to https://github.com/rkingon/Levee/blob/main/RELEASING.md#the-account-outside-any-release",
            Assert.Throws<CliException>(() => Docs.Read("decisions/levee-package-prefix-reservation.md")).Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// A link a release published to what has since moved opens where the site sends it (docs/sidebar.json's <c>moved</c>):
    /// every fragment it maps within the docs, and a page that's gone.
    /// </summary>
    [Fact]
    public void A_link_to_what_moved_opens_where_the_site_sends_it()
    {
        Assert.Equal(Docs.Read("decisions/a-child-a-converter-cant-read-holds-back-its-siblings.md"),
            Docs.Read("decisions/why-not/#a-child-its-converter-cant-read-holding-back-its-siblings-poll"));
        Assert.Equal(Docs.Read("clients"), Docs.Read("catalog"));
        using var manifest = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(BriefTests.Repo, "docs", "sidebar.json")));
        var unread = manifest.RootElement.GetProperty("moved").EnumerateObject()
            .SelectMany(page => page.Value.TryGetProperty("fragments", out var fragments)
                ? fragments.EnumerateObject().Select(f => (Link: $"{page.Name}#{f.Name}", To: f.Value.GetString()!)) : [])
            .Where(f => !f.To.Contains("://", StringComparison.Ordinal) && !f.To.StartsWith("rules/", StringComparison.Ordinal))
            // A status's heading is the page's own while some decision has the status, and only then not followed.
            .Where(f => !(f.Link.StartsWith("decisions#", StringComparison.Ordinal) && Docs.Decisions.Any(d => "decisions#" + d.Status == f.Link)))
            .Where(f => Throws(() => Docs.Read(f.Link)) || Docs.Read(f.Link) != Docs.Read(f.To))
            .Select(f => $"{f.Link} -> {f.To}");
        Assert.Empty(unread);
        // A page moved whole keeps the fragment, and a status heading the page doesn't write is followed where it moved.
        Assert.Equal(Docs.Read("clients#options"), Docs.Read("mcp#options"));
        if (Docs.Decisions.Any(d => d.Status == "open"))
        {
            Assert.NotEqual(Docs.Read("decisions/#built"), Docs.Read("decisions#open"));
        }
        else
        {
            Assert.Equal(Docs.Read("decisions/#built"), Docs.Read("decisions#open"));
        }
        Assert.Contains("moved outside the docs, to https://github.com/rkingon/Levee#read-more",
            Assert.Throws<CliException>(() => Docs.Read("overview#build")).Message, StringComparison.Ordinal);

        static bool Throws(Action read)
        {
            try
            {
                read();
                return false;
            }
            catch (CliException)
            {
                return true;
            }
        }
    }

    /// <summary>
    /// A link to main's files on GitHub reads the tree the tool was built from, as the site's pages do: a release's tag, main
    /// for a local build (which tree a version names is DocsTests').
    /// </summary>
    [Theory]
    [InlineData("v0.12.1")]
    [InlineData("main")]
    public void A_link_to_mains_files_reads_the_tools_own_tree(string tree)
    {
        Assert.Equal($"[the changelog](https://github.com/rkingon/Levee/blob/{tree}/CHANGELOG.md), [d](https://github.com/rkingon/Levee/tree/{tree}/docs)",
            Docs.OwnTree("[the changelog](https://github.com/rkingon/Levee/blob/main/CHANGELOG.md), [d](https://github.com/rkingon/Levee/tree/main/docs)", tree));
    }

    [Fact]
    public void A_shipped_page_links_the_tree_the_tool_was_built_from()
    {
        Assert.Contains($"https://github.com/rkingon/Levee/blob/{Docs.Tree}/CHANGELOG.md", Docs.Read("deploying#upgrading"), StringComparison.Ordinal);
    }

    [Fact]
    public void Why_not_lists_what_levee_held_or_declined_and_nothing_else()
    {
        var listed = Docs.Read("decisions/why-not").Split('\n').Where(l => l.StartsWith("- ", StringComparison.Ordinal)).ToList();

        Assert.Equal(Docs.Decisions.Count(d => d.Status is "held" or "declined"), listed.Count);
        Assert.All(listed, l => Assert.Matches(@"\((held|declined)(; (partly )?superseded by `decisions/[a-z0-9-]+\.md`)?\)$", l));
    }

    [Fact]
    public void Every_decision_ships_in_the_tool_its_siblings_linked_where_the_tool_reads_them_and_the_list_names_each()
    {
        var files = Directory.GetFiles(Path.Combine(BriefTests.Repo, "docs", "decisions"), "*.md").Select(Path.GetFileNameWithoutExtension).Order(StringComparer.Ordinal);
        var list = Docs.Read("decisions");

        Assert.Equal(files, Docs.Decisions.Select(d => d.File));
        Assert.All(Docs.Decisions, d => Assert.Contains($"\n- `decisions/{d.File}.md`: {d.Title} ({d.Status}{d.Superseded})\n", list, StringComparison.Ordinal));
        var sibling = System.Text.RegularExpressions.Regex.Match(Docs.Read("decisions/per-call-credentials.md"), @"\]\((decisions/a-vendor-key-in-the-urls-path\.md)\)");
        Assert.True(sibling.Success);
        Assert.StartsWith("# ", Docs.Read(sibling.Groups[1].Value), StringComparison.Ordinal);
        Assert.Contains("dotnet levee docs decisions lists them", Assert.Throws<CliException>(() => Docs.Read("decisions/no-such-decision.md")).Message, StringComparison.Ordinal);
        Assert.Contains("dotnet levee docs decisions lists them", Assert.Throws<CliException>(() => Docs.Read("decisions#no-such-title")).Message, StringComparison.Ordinal);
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
    public async Task The_brief_points_at_what_every_need_sits_in_each_a_section_the_tool_prints()
    {
        using var output = new StringWriter();
        await Levee.Cli.Cli.RunAsync(["brief"], output, TextWriter.Null, Path.GetTempPath(), ct: TestContext.Current.CancellationToken);
        var brief = output.ToString();
        var before = brief[..brief.IndexOf("\n## Index\n", StringComparison.Ordinal)];

        foreach (var (command, heading) in new[]
        {
            ("dotnet levee docs shape", "# The shape of an app"), ("dotnet levee docs postgres#per-operation", "## Per operation"),
            ("dotnet levee docs failures#every-kind-of-failure", "## Every kind of failure"), ("dotnet levee docs reference/errors", "# Error codes"),
        })
        {
            Assert.Contains($"`{command}`", before, StringComparison.Ordinal);
            Assert.StartsWith(heading, Docs.Read(command["dotnet levee docs ".Length..]), StringComparison.Ordinal);
        }
        Assert.Contains("| `internal` | Internal | 500 | unless it repeats |", Docs.Read("reference/errors"), StringComparison.Ordinal);
    }

    /// <summary>Each shape 0.12.0 added is named in the index itself, where an agent designs from, not only on its page.</summary>
    [Fact]
    public async Task The_briefs_index_names_each_shape_an_app_designs_from()
    {
        using var output = new StringWriter();
        await Levee.Cli.Cli.RunAsync(["brief"], output, TextWriter.Null, Path.GetTempPath(), ct: TestContext.Current.CancellationToken);
        var brief = output.ToString();
        var index = brief[brief.IndexOf("\n## Index\n", StringComparison.Ordinal)..];

        foreach (var named in new[]
        {
            "`o.PolledPer<TRoot, TChild>(...)`", "`InboundCadence.ByAge(...)`", "`o.ConnectFrom<TRoot, TKey>(\"<root>\", ...)`",
            "`o.Webhook<TSource>(pattern, \"<root>\")`", "`o.SignIn.SignsOut(...)`", "`connect/endsession`", "`scope=` at `connect/token`",
            "`[SignedIn(Caller.ParentClient)]`", "`AdmitsParentClients`", "`IInvitations.InviteAsync(organization, ...)`",
            "`IMemberships.GrantAsync(organization, ...)`", "`DeliverToParents`", "the top role's words", "`QuotaBy.Parent`",
            "`EnableScopePartitionReadOnly`",
        })
        {
            Assert.Contains(named, index, StringComparison.Ordinal);
        }
    }
}
