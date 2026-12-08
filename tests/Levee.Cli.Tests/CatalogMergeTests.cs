using Catalog = Levee.Cli.CatalogCommand.CatalogView;
using EventView = Levee.Cli.CatalogCommand.EventView;
using OperationTested = Levee.Cli.CatalogCommand.OperationTested;
using Tested = Levee.Cli.CatalogCommand.TestedView;
using View = Levee.Cli.CatalogCommand.OperationView;
using System.Text;

namespace Levee.Cli.Tests;

/// <summary>catalog.json merged by entry, as git's merge driver: what two changes made apart each did is kept, and only an entry both changed stops it.</summary>
public sealed class CatalogMergeTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("levee-merge-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    /// <summary>An operation whose input, its own type as in any build, reaches the shared <c>App.Tenant</c>.</summary>
    private static View Op(string name, string summary = "Does it.", string[]? refusals = null, string[]? errors = null, string tenant = "string", string? input = null)
    {
        input ??= "App." + string.Concat(name.Split('.').Select(w => char.ToUpperInvariant(w[0]) + w[1..]));
        return new(name, "member", Effects.Read, Idempotency.Safe, Platform: false, OperationScope.Input, Internal: false, Streams: false, Handled: true, summary,
            input, TypeRef.Parse("int"), Replayable: true, errors ?? [], refusals ?? ["access.denied"],
            new Dictionary<string, TypeShape>(StringComparer.Ordinal)
            {
                [input] = new RecordShape([new("tenant", TypeRef.Parse("App.Tenant"))]),
                ["App.Tenant"] = new RecordShape([new("value", TypeRef.Parse(tenant))]),
            });
    }

    private static Tested Testing(params (string Operation, string[] Codes)[] tests) =>
        new(tests.ToDictionary(t => t.Operation, t => new OperationTested(true, t.Codes), StringComparer.Ordinal), new Dictionary<string, IReadOnlyList<int>>(StringComparer.Ordinal));

    private static Catalog Of(params View[] operations) => new([.. operations.OrderBy(o => o.Name, StringComparer.Ordinal)]);

    private static Catalog Merged(Catalog @base, Catalog ours, Catalog theirs)
    {
        var (merged, conflicts) = CatalogMerge.Merge(@base, ours, theirs);
        Assert.Empty(conflicts);
        return merged!;
    }

    [Fact]
    public void Two_operations_added_between_the_same_neighbours_are_both_kept_in_the_order_the_build_writes()
    {
        var @base = Of(Op("notes.archive"), Op("notes.list"));

        var merged = Merged(@base, Of(Op("notes.archive"), Op("notes.create"), Op("notes.list")), Of(Op("notes.archive"), Op("notes.delete"), Op("notes.list")));

        Assert.Equal(CatalogFile.Serialize(Of(Op("notes.archive"), Op("notes.create"), Op("notes.delete"), Op("notes.list"))), CatalogFile.Serialize(merged));
    }

    [Fact]
    public void One_sides_edit_and_the_others_addition_and_removal_are_each_kept()
    {
        var @base = Of(Op("notes.archive"), Op("notes.list"), Op("notes.pin"));

        var merged = Merged(@base, Of(Op("notes.archive", "Archives it."), Op("notes.list"), Op("notes.pin")), Of(Op("notes.archive"), Op("notes.create"), Op("notes.list")));

        Assert.Equal(CatalogFile.Serialize(Of(Op("notes.archive", "Archives it."), Op("notes.create"), Op("notes.list"))), CatalogFile.Serialize(merged));
    }

    [Fact]
    public void The_same_change_on_both_sides_is_made_once()
    {
        var both = Of(Op("notes.create"), Op("notes.list", "Lists them."));

        Assert.Equal(CatalogFile.Serialize(both), CatalogFile.Serialize(Merged(Of(Op("notes.list")), both, both)));
    }

    [Theory]
    [InlineData("Lists them.", "Lists the notes.")]
    [InlineData("Lists them.", null)]
    public void An_operation_both_sides_changed_differently_is_named_and_nothing_is_merged(string ours, string? theirs)
    {
        var @base = Of(Op("notes.create"), Op("notes.list"));

        var (merged, conflicts) = CatalogMerge.Merge(@base, Of(Op("notes.create"), Op("notes.list", ours)),
            theirs is null ? Of(Op("notes.create")) : Of(Op("notes.create"), Op("notes.list", theirs)));

        Assert.Null(merged);
        Assert.Equal(["notes.list"], conflicts);
    }

    [Fact]
    public void A_refusal_one_side_adds_is_every_operations_the_others_new_one_too()
    {
        var @base = Of(Op("notes.list"));
        string[] both = ["access.denied", "admission.closed"];

        var merged = Merged(@base, Of(Op("notes.list", refusals: both)), Of(Op("notes.create"), Op("notes.list")));

        Assert.Equal(CatalogFile.Serialize(Of(Op("notes.create", refusals: both), Op("notes.list", refusals: both))), CatalogFile.Serialize(merged));
    }

    [Fact]
    public void A_side_that_removed_its_last_operation_says_nothing_of_the_refusals()
    {
        var merged = Merged(Of(Op("notes.list")), Of(), Of(Op("notes.create"), Op("notes.list")));

        Assert.Equal(CatalogFile.Serialize(Of(Op("notes.create"))), CatalogFile.Serialize(merged));
    }

    [Fact]
    public void A_type_two_new_operations_describe_differently_is_left_to_check()
    {
        var merged = Merged(Of(), Of(Op("billing.list", tenant: "Guid")), Of(Op("notes.list")));

        Assert.Equal(["billing.list", "notes.list"], merged.Operations.Select(o => o.Name));
    }

    [Fact]
    public void An_operation_each_side_renamed_its_own_way_is_named_and_nothing_is_merged()
    {
        var (merged, conflicts) = CatalogMerge.Merge(Of(Op("notes.list")), Of(Op("notes.all", input: "App.NotesList")), Of(Op("notes.every", input: "App.NotesList")));

        Assert.Null(merged);
        Assert.Equal(["the operation whose input is App.NotesList (named notes.all and notes.every)"], conflicts);
    }

    [Fact]
    public void An_operation_one_side_renamed_is_renamed()
    {
        var merged = Merged(Of(Op("notes.list"), Op("notes.pin")), Of(Op("notes.all", input: "App.NotesList"), Op("notes.pin")), Of(Op("notes.list"), Op("notes.pin", "Pins it.")));

        Assert.Equal(CatalogFile.Serialize(Of(Op("notes.all", input: "App.NotesList"), Op("notes.pin", "Pins it."))), CatalogFile.Serialize(merged));
    }

    [Fact]
    public void A_type_one_side_changed_that_the_others_new_operation_carries_as_it_was_is_named()
    {
        var @base = Of(Op("notes.list"));

        var (merged, conflicts) = CatalogMerge.Merge(@base, Of(Op("notes.list", tenant: "Guid")), Of(Op("notes.create"), Op("notes.list")));

        Assert.Null(merged);
        Assert.Equal(["the type App.Tenant (one side changed it, and an entry from the other carries it as it was)"], conflicts);
    }

    [Fact]
    public void What_a_side_tests_of_an_operation_or_a_code_the_other_removed_goes_as_the_build_drops_it()
    {
        var @base = Of(Op("notes.create", errors: ["notes.closed", "notes.full"]), Op("notes.list"));
        var ours = Of(Op("notes.create", errors: ["notes.full"]));
        var theirs = @base with { Tested = Testing(("notes.create", ["notes.closed", "notes.full"]), ("notes.list", [])) };

        var merged = Merged(@base, ours, theirs);

        Assert.Equal(["notes.create"], merged.Operations.Select(o => o.Name));
        Assert.Equal(["notes.full"], Assert.Single(merged.Tested!.Operations).Value.Codes);
    }

    [Fact]
    public void What_a_side_tests_of_an_operation_whose_input_the_other_replaced_counts_for_nothing()
    {
        var @base = Of(Op("notes.create"));
        var replaced = Of(Op("notes.create", input: "App.CreateNote2"));

        var merged = Merged(@base, replaced, @base with { Tested = Testing(("notes.create", [])) });

        Assert.Empty(merged.Tested!.Operations);
    }

    [Fact]
    public void What_both_sides_test_alike_counts_where_either_tested_the_operation_the_merge_keeps()
    {
        var @base = Of(Op("notes.create"));
        var replaced = Of(Op("notes.create", input: "App.CreateNote2"));
        var sent = Testing(("notes.create", []));

        Assert.Single(Merged(@base, @base with { Tested = sent }, replaced with { Tested = sent }).Tested!.Operations);
        Assert.Single(Merged(@base, replaced with { Tested = sent }, @base with { Tested = sent }).Tested!.Operations);
    }

    [Fact]
    public void A_send_one_side_asserts_of_its_new_input_holds_though_the_other_asserted_a_code_of_the_old_one()
    {
        var @base = Of(Op("notes.send", errors: ["notes.closed"])) with { Tested = Testing(("notes.send", [])) };
        var replaced = Of(Op("notes.send", errors: ["notes.closed"], input: "App.SendNote2")) with { Tested = Testing(("notes.send", [])) };

        var merged = Merged(@base, replaced, @base with { Tested = Testing(("notes.send", ["notes.closed"])) });

        var still = Assert.Single(merged.Tested!.Operations).Value;
        Assert.Equal((true, 0), (still.Sent, still.Codes.Count));
    }

    [Fact]
    public void What_one_side_stops_publishing_of_its_tests_goes_and_the_file_is_a_list_again()
    {
        var @base = Of(Op("notes.list")) with { Tested = Testing() };

        var merged = Merged(@base, Of(Op("notes.list")), Of(Op("notes.list", "Lists them.")) with { Tested = Testing() });

        Assert.Null(merged.Tested);
        Assert.StartsWith("[\n", CatalogFile.Serialize(merged), StringComparison.Ordinal);
    }

    [Fact]
    public void Two_first_publications_over_the_scaffolds_placeholder_merge_into_a_published_catalog()
    {
        var placeholder = CatalogFile.Parse(NewApp.Placeholders[^1]("Acme.Billing"), "catalog.json");
        var ping = Assert.Single(placeholder.Operations);
        static Catalog With(Catalog catalog, View op) => catalog with { Operations = [.. catalog.Operations.Append(op).OrderBy(o => o.Name, StringComparer.Ordinal)] };

        var merged = Merged(placeholder, With(placeholder, Op("notes.create", refusals: [.. ping.Refusals])), With(placeholder, Op("notes.list", refusals: [.. ping.Refusals])));
        var text = CatalogFile.Serialize(merged);

        Assert.Equal(["health.ping", "notes.create", "notes.list"], merged.Operations.Select(o => o.Name));
        Assert.False(NewApp.Scaffolded(text));
        Assert.Empty(CatalogDiff.Of(text, "catalog.json", merged));
    }

    [Fact]
    public void What_each_side_tests_is_kept_and_an_event_one_side_declares_makes_the_file_an_object()
    {
        var @base = Of(Op("notes.create"), Op("notes.list"));
        var issued = new EventView("Note Issued", "App.Issued", new Dictionary<string, TypeShape>(StringComparer.Ordinal) { ["App.Issued"] = new RecordShape([]) });

        var merged = Merged(@base, @base with { Tested = Testing(("notes.create", [])) }, new Catalog(@base.Operations, [issued], Testing(("notes.list", []))));

        Assert.Equal(["notes.create", "notes.list"], merged.Tested!.Operations.Keys);
        Assert.Equal("Note Issued", Assert.Single(merged.Events).Name);
        Assert.StartsWith("{\n  \"operations\": [", CatalogFile.Serialize(merged), StringComparison.Ordinal);
    }

    [Fact]
    public async Task As_gits_driver_it_writes_the_merge_over_ours_where_git_would_have_conflicted()
    {
        var @base = Write("base", Of(Op("notes.archive"), Op("notes.list")));
        var ours = Write("ours", Of(Op("notes.archive"), Op("notes.create"), Op("notes.list")));
        var theirs = Write("theirs", Of(Op("notes.archive"), Op("notes.delete"), Op("notes.list")));

        var (code, output, error) = await Run("catalog", "merge", @base, ours, theirs, "src/App.Host/catalog.json");

        Assert.Equal((0, "", ""), (code, output, error));
        Assert.Equal(CatalogFile.Serialize(Of(Op("notes.archive"), Op("notes.create"), Op("notes.delete"), Op("notes.list"))), await File.ReadAllTextAsync(ours, TestContext.Current.CancellationToken));
        // What it's for: git's line merge of the same three conflicts.
        Write("ours", Of(Op("notes.archive"), Op("notes.create"), Op("notes.list")));
        var lines = await Child.RunAsync(GitStart("merge-file", "-p", ours, @base, theirs), Child.Evaluate, TestContext.Current.CancellationToken);
        Assert.NotEqual(0, lines.Code);
    }

    [Fact]
    public async Task As_gits_driver_an_entry_both_changed_falls_back_to_gits_markers_naming_it()
    {
        var @base = Write("base", Of(Op("notes.list")));
        var ours = Write("ours", Of(Op("notes.list", "Lists them.")));
        var theirs = Write("theirs", Of(Op("notes.list", "Lists the notes.")));

        var (code, said, output) = await Run("catalog", "merge", @base, ours, theirs, "src/App.Host/catalog.json", "10");

        Assert.Equal("", said);
        Assert.Contains("src/App.Host/catalog.json: both sides changed notes.list, so it's left unmerged, as git merges its lines.", output, StringComparison.Ordinal);
        Assert.Contains("Fix: merge the code, then take either side (git checkout --theirs -- src/App.Host/catalog.json, at the repository's root), write the merged "
            + "build's catalog over it from its project's directory (cd src/App.Host && dotnet levee catalog . --write)", output, StringComparison.Ordinal);
        Assert.Equal(1, code);
        var left = await File.ReadAllTextAsync(ours, TestContext.Current.CancellationToken);
        // At the width the path's conflict-marker-size gives (%L), which rerere reads them by.
        Assert.Contains("<<<<<<<<<< src/App.Host/catalog.json (ours)", left, StringComparison.Ordinal);
        Assert.Contains(">>>>>>>>>> src/App.Host/catalog.json (theirs)", left, StringComparison.Ordinal);
    }

    [Fact]
    public async Task As_gits_driver_a_file_both_sides_added_merges_over_an_empty_base()
    {
        var @base = Path.Combine(_dir, "base");
        File.WriteAllText(@base, "");
        var ours = Write("ours", Of(Op("notes.create")));
        var theirs = Write("theirs", Of(Op("notes.list")));

        var (code, _, _) = await Run("catalog", "merge", @base, ours, theirs, "catalog.json");

        Assert.Equal(0, code);
        Assert.Equal(CatalogFile.Serialize(Of(Op("notes.create"), Op("notes.list"))), await File.ReadAllTextAsync(ours, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task As_gits_driver_a_catalog_json_that_isnt_levees_is_merged_as_git_merges_lines()
    {
        var @base = Path.Combine(_dir, "base");
        var ours = Path.Combine(_dir, "ours");
        var theirs = Path.Combine(_dir, "theirs");
        File.WriteAllText(@base, "{\n  \"a\": 1,\n  \"b\": 2,\n  \"c\": 3\n}\n");
        File.WriteAllText(ours, "{\n  \"a\": 10,\n  \"b\": 2,\n  \"c\": 3\n}\n");
        File.WriteAllText(theirs, "{\n  \"a\": 1,\n  \"b\": 2,\n  \"c\": 30\n}\n");

        var (code, output, _) = await Run("catalog", "merge", @base, ours, theirs, "web/catalog.json");

        Assert.Equal((0, ""), (code, output));
        Assert.Equal("{\n  \"a\": 10,\n  \"b\": 2,\n  \"c\": 30\n}\n", await File.ReadAllTextAsync(ours, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task As_gits_driver_a_catalog_no_reader_of_it_expects_is_merged_as_git_merges_lines()
    {
        // An event's type with no kind: a reader of the file throws something other than its own refusal.
        var broken = CatalogFile.Serialize(Of(Op("notes.list"))).Replace("\"kind\": \"record\"", "\"shape\": \"record\"", StringComparison.Ordinal);
        var @base = Path.Combine(_dir, "base");
        var ours = Path.Combine(_dir, "ours");
        var theirs = Path.Combine(_dir, "theirs");
        File.WriteAllText(@base, broken);
        File.WriteAllText(ours, broken.Replace("Does it.", "Lists them.", StringComparison.Ordinal));
        File.WriteAllText(theirs, broken.Replace("access.denied", "access.refused", StringComparison.Ordinal));

        var (code, _, _) = await Run("catalog", "merge", @base, ours, theirs, "src/App.Host/catalog.json");

        Assert.Equal(0, code);
        Assert.Equal(broken.Replace("Does it.", "Lists them.", StringComparison.Ordinal).Replace("access.denied", "access.refused", StringComparison.Ordinal),
            await File.ReadAllTextAsync(ours, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Under_git_two_branches_adding_neighbouring_operations_merge_clean_as_the_bytes_the_build_writes()
    {
        var (repo, catalog) = await RepositoryAsync(Of(Op("notes.archive"), Op("notes.list")));
        await BranchesAsync(repo, catalog, Of(Op("notes.archive"), Op("notes.create"), Op("notes.list")), Of(Op("notes.archive"), Op("notes.delete"), Op("notes.list")));

        await Git(repo, "merge", "-q", "--no-edit", "create");

        // The blob committed, not the checkout: core.autocrlf would convert the checkout's line endings.
        var expected = Path.Combine(_dir, "expected");
        await File.WriteAllTextAsync(expected, CatalogFile.Serialize(Of(Op("notes.archive"), Op("notes.create"), Op("notes.delete"), Op("notes.list"))),
            new UTF8Encoding(false), TestContext.Current.CancellationToken);
        Assert.Equal(await GitOutput(repo, "hash-object", "--no-filters", expected), await GitOutput(repo, "rev-parse", $"HEAD:{catalog}"));
    }

    [Fact]
    public async Task Under_git_an_operation_both_branches_changed_is_left_unmerged_though_its_lines_merge()
    {
        var (repo, catalog) = await RepositoryAsync(Of(Op("notes.list")));
        var edited = Op("notes.list") with { Access = "admin" };
        await BranchesAsync(repo, catalog, Of(edited), Of(Op("notes.list", "Lists them.")));

        var merged = await Child.RunAsync(GitStart("-C", repo, "merge", "--no-edit", "create"), Child.Build, TestContext.Current.CancellationToken);

        Assert.NotEqual(0, merged.Code);
        Assert.Contains("both sides changed notes.list", merged.Said, StringComparison.Ordinal);
        Assert.Equal(3, (await GitOutput(repo, "ls-files", "-u", "--", catalog)).Split('\n').Length);
        // Its lines merged clean, so no markers: unmerged because only the build can say which access and summary it has.
        Assert.DoesNotContain("<<<<<<<", await File.ReadAllTextAsync(Path.Combine(repo, catalog), TestContext.Current.CancellationToken), StringComparison.Ordinal);
    }

    private async Task<(string Repo, string Catalog)> RepositoryAsync(Catalog first)
    {
        var repo = Directory.CreateDirectory(Path.Combine(_dir, "repo")).FullName;
        var cli = typeof(CatalogMerge).Assembly.Location;
        await Git(repo, "init", "-q", "-b", "main");
        await Git(repo, "config", "user.email", "test@example.com");
        await Git(repo, "config", "user.name", "Test");
        await Git(repo, "config", "core.autocrlf", "true");
        await Git(repo, "config", $"merge.{CatalogMerge.Driver}.driver", $"dotnet exec '{cli}' catalog merge %O %A %B %P %L");
        await File.WriteAllTextAsync(Path.Combine(repo, ".gitattributes"), $"src/App.Host/catalog.json merge={CatalogMerge.Driver}\n", TestContext.Current.CancellationToken);
        const string catalog = "src/App.Host/catalog.json";
        Directory.CreateDirectory(Path.Combine(repo, "src", "App.Host"));
        await File.WriteAllTextAsync(Path.Combine(repo, catalog), CatalogFile.Serialize(first), TestContext.Current.CancellationToken);
        await Git(repo, "add", ".");
        await Git(repo, "commit", "-q", "-m", "base");
        return (repo, catalog);
    }

    /// <summary>A branch <c>create</c> writing <paramref name="theirs"/>, and main moved on to <paramref name="ours"/>.</summary>
    private static async Task BranchesAsync(string repo, string catalog, Catalog ours, Catalog theirs)
    {
        await Git(repo, "checkout", "-q", "-b", "create");
        await File.WriteAllTextAsync(Path.Combine(repo, catalog), CatalogFile.Serialize(theirs), TestContext.Current.CancellationToken);
        await Git(repo, "commit", "-q", "-am", "theirs");
        await Git(repo, "checkout", "-q", "main");
        await File.WriteAllTextAsync(Path.Combine(repo, catalog), CatalogFile.Serialize(ours), TestContext.Current.CancellationToken);
        await Git(repo, "commit", "-q", "-am", "ours");
    }

    private static async Task<string> GitOutput(string repo, params string[] args)
    {
        var ran = await Child.RunAsync(GitStart(["-C", repo, .. args]), Child.Build, TestContext.Current.CancellationToken);
        Assert.True(ran.Code == 0, $"git {string.Join(' ', args)}: {ran.Said}");
        return ran.Output.Trim();
    }

    private string Write(string name, Catalog catalog)
    {
        var path = Path.Combine(_dir, name);
        File.WriteAllText(path, CatalogFile.Serialize(catalog));
        return path;
    }

    private async Task<(int Code, string Output, string Error)> Run(params string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var code = await Levee.Cli.Cli.RunAsync(args, output, error, _dir);
        return (code, output.ToString(), error.ToString());
    }

    private static System.Diagnostics.ProcessStartInfo GitStart(params string[] args)
    {
        var start = new System.Diagnostics.ProcessStartInfo("git");
        foreach (var arg in args)
        {
            start.ArgumentList.Add(arg);
        }
        return start;
    }

    private static async Task Git(string repo, params string[] args)
    {
        var ran = await Child.RunAsync(GitStart(["-C", repo, .. args]), Child.Build, TestContext.Current.CancellationToken);
        Assert.True(ran.Code == 0, $"git {string.Join(' ', args)}: {ran.Said}");
    }
}
