using Microsoft.CodeAnalysis;
using Catalog = Levee.Cli.CatalogCommand.CatalogView;
using View = Levee.Cli.CatalogCommand.OperationView;

namespace Levee.Cli.Tests;

/// <summary>
/// Each access word's line in <c>catalog.json</c>: read from the project that declares it beside its operations, published
/// as <c>access</c>, held by <c>diff</c> as a description, merged word by word.
/// </summary>
public sealed class AccessCatalogTests
{
    private const string Notes = """
        using Levee;
        [assembly: AccessWord("member", "Read your team's notes.")]
        namespace App;
        [Operation("notes.ping", "member", Platform = true)] public sealed record Ping() : IOperation<int>;
        """;

    private static View Op(string name, string access = "member") =>
        new(name, access, Effects.Read, Idempotency.Safe, Platform: true, OperationScope.Platform, Internal: false, Streams: false, Handled: true, "", "App." + name,
            TypeRef.Parse("int"), Replayable: true, [], [], new Dictionary<string, TypeShape>(StringComparer.Ordinal) { ["App." + name] = new RecordShape([]) });

    private static Catalog Of(IReadOnlyDictionary<string, string> access, params View[] operations) =>
        new Catalog([.. operations.OrderBy(o => o.Name, StringComparer.Ordinal)]) { Access = new SortedDictionary<string, string>(access.ToDictionary(), StringComparer.Ordinal) };

    private static Dictionary<string, string> Lines(params (string Word, string Line)[] lines) => lines.ToDictionary(l => l.Word, l => l.Line, StringComparer.Ordinal);

    [Fact]
    public void A_projects_lines_are_published_as_access_and_read_back()
    {
        var published = Generated.Published(Notes);
        var text = CatalogFile.Serialize(published);

        Assert.Equal(Lines(("member", "Read your team's notes.")), published.Access);
        Assert.Contains("""
              "access": {
                "member": "Read your team's notes."
              }
            """.ReplaceLineEndings("\n"), text, StringComparison.Ordinal);
        Assert.Equal(text, CatalogFile.Serialize(CatalogFile.Parse(text, "the build")));
        Assert.Empty(CatalogDiff.Of(text, "the build", published));
    }

    [Fact]
    public void A_catalog_from_before_lines_reads_as_describing_none()
    {
        var array = CatalogFile.Serialize(Of(Lines(), Op("notes.ping")));
        var withEvents = CatalogFile.Serialize(Of(Lines(), Op("notes.ping")) with { Events = [new("note_pinged", "App.Pinged", new Dictionary<string, TypeShape>
        {
            ["App.Pinged"] = new RecordShape([]),
        })] });

        Assert.StartsWith("[", array, StringComparison.Ordinal);
        Assert.Empty(CatalogFile.Parse(array, "a catalog").Access);
        Assert.DoesNotContain("\"access\": {", withEvents, StringComparison.Ordinal);
        Assert.Empty(CatalogFile.Parse(withEvents, "a catalog").Access);
    }

    [Theory]
    [InlineData("""{ "notes.read": "Read your notes." }""", "it describes the access word 'notes.read', which none of its operations declares")]
    [InlineData("""{ "member": " " }""", "the access word 'member': its line says nothing")]
    [InlineData("""{ "member": null }""", "the access word 'member': its line says nothing")]
    [InlineData("""{ "member": "Read your notes.\nAnd write them." }""", "the access word 'member': its line breaks across lines")]
    public void A_line_edited_into_one_the_build_wouldnt_write_is_refused(string access, string why)
    {
        var text = System.Text.RegularExpressions.Regex.Replace(CatalogFile.Serialize(Of(Lines(("member", "Read your notes.")), Op("notes.ping"))),
            "\"access\": \\{[^}]*\\}", "\"access\": " + access.Replace("\n", "\\n", StringComparison.Ordinal));

        var refused = Assert.Throws<CliException>(() => CatalogFile.Parse(text, "catalog.json"));

        Assert.Contains(why, refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_line_added_changed_or_removed_is_listed_and_strands_no_one()
    {
        var was = Of(Lines(("member", "Read your notes."), ("owner", "Run your tenant.")), Op("notes.ping"), Op("tenants.close", "owner"));
        var now = Of(Lines(("member", "Read and write your notes."), ("guest", "Look around.")), Op("notes.ping"), Op("tenants.close", "owner"), Op("tours.take", "guest"));

        var changes = CatalogDiff.Between(was, now).Where(c => c.Operation is null).ToList();

        Assert.All(changes, c => Assert.False(c.Breaking));
        Assert.Equal([
            "the access word 'guest' is described: \"Look around.\".",
            "the access word 'member' is described as \"Read and write your notes.\", was \"Read your notes.\".",
            "the access word 'owner' is no longer described (it was \"Run your tenant.\").",
        ], changes.Select(c => c.Message));
    }

    [Fact]
    public void A_line_edited_alone_is_an_unrecorded_change_until_the_catalog_is_written_again()
    {
        var built = Generated.Published(Notes);
        var published = CatalogFile.Serialize(built with { Access = new SortedDictionary<string, string>(StringComparer.Ordinal) { ["member"] = "Read your notes." } });

        var change = Assert.Single(CatalogDiff.Of(published, "catalog.json", built));

        Assert.Equal((null, false), (change.Operation, change.Breaking));
        Assert.Equal("the access word 'member' is described as \"Read your team's notes.\", was \"Read your notes.\".", change.Message);
        Assert.Empty(CatalogDiff.Of(CatalogFile.Serialize(built), "catalog.json", built));
    }

    [Fact]
    public void Lines_each_side_changed_apart_merge_word_by_word()
    {
        var @base = Of(Lines(("member", "Read your notes."), ("owner", "Run your tenant.")), Op("notes.ping"), Op("tenants.close", "owner"));
        var ours = Of(Lines(("member", "Read and write your notes."), ("owner", "Run your tenant.")), Op("notes.ping"), Op("tenants.close", "owner"));
        var theirs = Of(Lines(("member", "Read your notes."), ("owner", "Run and close your tenant.")), Op("notes.ping"), Op("tenants.close", "owner"));

        var (merged, conflicts) = CatalogMerge.Merge(@base, ours, theirs);

        Assert.Empty(conflicts);
        Assert.Equal(CatalogFile.Serialize(Of(Lines(("member", "Read and write your notes."), ("owner", "Run and close your tenant.")), Op("notes.ping"),
            Op("tenants.close", "owner"))), CatalogFile.Serialize(merged!));
    }

    [Fact]
    public void A_line_both_sides_changed_differently_or_left_with_no_operation_is_a_conflict()
    {
        var @base = Of(Lines(("member", "Read your notes.")), Op("notes.ping"), Op("tenants.close", "owner"));

        var (_, both) = CatalogMerge.Merge(@base, Of(Lines(("member", "Read and write your notes.")), Op("notes.ping"), Op("tenants.close", "owner")),
            Of(Lines(("member", "Read your team's notes.")), Op("notes.ping"), Op("tenants.close", "owner")));
        var (_, orphaned) = CatalogMerge.Merge(@base, Of(Lines(("member", "Read your notes."), ("owner", "Run your tenant.")), Op("notes.ping"), Op("tenants.close", "owner")),
            Of(Lines(("member", "Read your notes.")), Op("notes.ping")));

        Assert.Equal(["the access word member's line"], both);
        Assert.Equal(["the access word owner's line (no operation declares owner once merged)"], orphaned);
    }

    [Fact]
    public void A_hosts_lines_are_its_own_projects_not_those_of_a_contracts_project_it_only_calls()
    {
        using var build = new Generated();
        List<MetadataReference> framework = [.. Generated.Framework(Generated.Runtime), .. build.Levee()];
        var contracts = build.Compile("Contracts", "App.Contracts", framework, Generated.Usings, Notes);
        var remote = build.Compile("Contracts", "Remote.Contracts", framework, Generated.Usings, """
            using Levee;
            [assembly: AccessWord("member", "Read the remote's notes.")]
            namespace Remote;
            [Operation("remote.ping", "member", Platform = true)] public sealed record Ping() : IOperation<int>;
            """);
        var application = build.Compile("Application", "App.Application", [.. framework, MetadataReference.CreateFromFile(contracts)], Generated.Usings, """
            using Levee;
            namespace App;
            public sealed class PingHandler : IOperationHandler<Ping, int>
            {
                public Task<Result<int>> HandleAsync(Ping operation, OperationContext context, CancellationToken ct) => Task.FromResult(Result<int>.Success(1));
            }
            """);
        var composition = build.Compile("Composition", "App.Composition", [.. framework, MetadataReference.CreateFromFile(contracts), MetadataReference.CreateFromFile(application)],
            Generated.Usings, "namespace App; internal static class Wiring;");
        var host = build.Compile("Host", "App.Host", [.. framework, MetadataReference.CreateFromFile(composition), MetadataReference.CreateFromFile(remote)],
            Generated.Usings, "namespace App; public static class Calls { public static System.Type Served => typeof(Levee.Generated.LeveeComposition); public static System.Type Remote => typeof(Remote.Ping); }");

        Assert.Equal(Lines(("member", "Read your team's notes.")), CatalogCommand.Read(host).Access);
        Assert.Equal(Lines(("member", "Read your team's notes.")), CatalogCommand.Read(build.Directory).Access);
    }

    [Fact]
    public void A_line_only_a_contracts_project_the_host_calls_declares_isnt_its()
    {
        using var build = new Generated();
        List<MetadataReference> framework = [.. Generated.Framework(Generated.Runtime), .. build.Levee()];
        var contracts = build.Compile("Contracts", "App.Contracts", framework, Generated.Usings, Notes.Replace("""[assembly: AccessWord("member", "Read your team's notes.")]""", "",
            StringComparison.Ordinal));
        var remote = build.Compile("Contracts", "Remote.Contracts", framework, Generated.Usings, """
            using Levee;
            [assembly: AccessWord("member", "Read the remote's notes.")]
            namespace Remote;
            [Operation("remote.ping", "member", Platform = true)] public sealed record Ping() : IOperation<int>;
            """);
        var application = build.Compile("Application", "App.Application", [.. framework, MetadataReference.CreateFromFile(contracts)], Generated.Usings, """
            using Levee;
            namespace App;
            public sealed class PingHandler : IOperationHandler<Ping, int>
            {
                public Task<Result<int>> HandleAsync(Ping operation, OperationContext context, CancellationToken ct) => Task.FromResult(Result<int>.Success(1));
            }
            """);
        var composition = build.Compile("Composition", "App.Composition", [.. framework, MetadataReference.CreateFromFile(contracts), MetadataReference.CreateFromFile(application)],
            Generated.Usings, "namespace App; internal static class Wiring;");
        var host = build.Compile("Host", "App.Host", [.. framework, MetadataReference.CreateFromFile(composition), MetadataReference.CreateFromFile(remote)],
            Generated.Usings, "namespace App; public static class Calls { public static System.Type Served => typeof(Levee.Generated.LeveeComposition); public static System.Type Remote => typeof(Remote.Ping); }");

        Assert.Empty(CatalogCommand.Read(host).Access);
    }

    [Fact]
    public void An_assembly_whose_lines_the_build_would_refuse_is_refused_as_its_catalog_is_read()
    {
        using var build = new Generated();
        var contracts = build.CompileRefused("Contracts", "App.Contracts", [.. Generated.Framework(Generated.Runtime), .. build.Levee()], Generated.Usings,
            Notes.Replace("""[assembly: AccessWord("member", "Read your team's notes.")]""",
                """[assembly: AccessWord("member", "Read your team's notes.")] [assembly: AccessWord("member", "Read and write your team's notes.")]""", StringComparison.Ordinal));

        var refused = Assert.Throws<CliException>(() => CatalogCommand.Read(contracts));

        Assert.StartsWith("The access word 'member' is described 2 times in App.Contracts", refused.Message, StringComparison.Ordinal);
    }
}
