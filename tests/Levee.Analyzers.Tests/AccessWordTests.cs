using System.Globalization;
using Microsoft.CodeAnalysis;

namespace Levee.Analyzers.Tests;

/// <summary>
/// An access word is described once, in one line, beside an operation that declares it (LEVEE154), and every generated
/// catalog carries the lines its operations' words need.
/// </summary>
public sealed class AccessWordTests
{
    private static readonly MetadataReference Levee = GeneratorTests.Levee;

    private static string Contracts(string area, string lines, string access = "member", bool @internal = false) => $$"""
        using Levee;
        {{lines}}
        namespace App.{{area}};
        [Operation("{{area.ToLowerInvariant()}}.list", "{{access}}", Summary = "Lists.", Platform = true{{(@internal ? ", Internal = true" : "")}})]
        public sealed record List{{area}} : IOperation<int>;
        """;

    // Fully qualified, so one file holds several, or follows a contract.
    private static string Handler(string area) => $$"""
        internal sealed class List{{area}}Handler : global::Levee.IOperationHandler<global::App.{{area}}.List{{area}}, int>
        {
            public global::System.Threading.Tasks.Task<global::Levee.Result<int>> HandleAsync(global::App.{{area}}.List{{area}} operation,
                global::Levee.OperationContext context, global::System.Threading.CancellationToken ct) =>
                global::System.Threading.Tasks.Task.FromResult(global::Levee.Result<int>.Success(1));
        }
        """;

    private const string Wiring = "public static class Wiring;";

    private static string Message(Diagnostic diagnostic) => diagnostic.GetMessage(CultureInfo.InvariantCulture);

    [Fact]
    public async Task A_line_beside_the_operations_of_its_word_is_carried_by_its_projects_catalog_and_the_composition()
    {
        var contracts = await Probe.CompileAsync("Contracts", Contracts("Notes", """[assembly: AccessWord("member", "Read your team's notes.")]"""), "App.Notes.Contracts", Levee);
        var application = await Probe.CompileAsync("Application", Handler("Notes"), "App.Application", Levee, GeneratorTests.Di, contracts.Reference());
        var composition = await Probe.CompileAsync("Composition", Wiring, "App.Composition", Levee, GeneratorTests.Di, GeneratorTests.Configuration,
            contracts.Reference(), application.Reference());

        Assert.Empty(contracts.Errors);
        Assert.Empty(composition.Errors);
        Assert.Contains("""words: new global::System.Collections.Generic.KeyValuePair<string, string>[] { new("member", "Read your team's notes.") });""",
            contracts.Generated("Levee.Contracts.g.cs"), StringComparison.Ordinal);
        Assert.Contains("""words: new global::System.Collections.Generic.KeyValuePair<string, string>[] { new("member", "Read your team's notes.") });""",
            composition.Generated("Levee.Composition.g.cs"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_word_with_no_line_is_built_as_it_was()
    {
        var contracts = await Probe.CompileAsync("Contracts", Contracts("Notes", ""), "App.Notes.Contracts", Levee);

        Assert.Empty(contracts.Errors);
        Assert.DoesNotContain("words:", contracts.Generated("Levee.Contracts.g.cs"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_word_described_twice_in_a_project_is_refused_on_each_line()
    {
        var output = await Probe.CompileAsync("Contracts", Contracts("Notes", """
            [assembly: AccessWord("member", "Read your team's notes.")]
            [assembly: AccessWord("member", "Read and write your team's notes.")]
            """), "App.Notes.Contracts", Levee);

        Assert.Equal(["LEVEE154", "LEVEE154"], output.Ids);
        Assert.Equal("The access word 'member' is described 2 times in App.Notes.Contracts, and a person consenting reads one line for it. "
            + "Fix: keep one [assembly: AccessWord(\"member\", \"<YourLine>\")], in one project whose own operations declare 'member' (dotnet levee explain LEVEE154)",
            Message(output.Errors[0]));
    }

    [Fact]
    public async Task A_line_for_a_word_no_operation_of_its_project_declares_is_refused()
    {
        var output = await Probe.CompileAsync("Contracts", Contracts("Notes", """[assembly: AccessWord("notes.read", "Read your team's notes.")]"""), "App.Notes.Contracts", Levee);

        var refused = Assert.Single(output.Errors);
        Assert.Equal("LEVEE154", refused.Id);
        Assert.Equal("The access word 'notes.read' is described in App.Notes.Contracts, and no operation of App.Notes.Contracts declares it: its line belongs beside the "
            + "operations it describes. Fix: move [assembly: AccessWord(\"notes.read\", \"<YourLine>\")] to the project whose own operations declare 'notes.read', "
            + "or remove it if none does (dotnet levee explain LEVEE154)", Message(refused));
        Assert.Contains("AccessWord(\"notes.read\"", refused.Location.SourceTree!.ToString().Substring(refused.Location.SourceSpan.Start, refused.Location.SourceSpan.Length),
            StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("\"\"", "its line says nothing")]
    [InlineData("\"Read your notes.\\nAnd write them.\"", "its line breaks across lines")]
    [InlineData("\"Read your notes.\\vAnd write them.\"", "its line breaks across lines")]
    [InlineData("\"Read your notes.\\fAnd write them.\"", "its line breaks across lines")]
    public async Task A_line_a_person_cant_read_as_one_is_refused(string line, string why)
    {
        var output = await Probe.CompileAsync("Contracts", Contracts("Notes", $"[assembly: AccessWord(\"member\", {line})]"), "App.Notes.Contracts", Levee);

        var refused = Assert.Single(output.Errors);
        Assert.Equal($"The access word 'member' is described by a line that can't be shown to a person consenting: {why}. Fix: one line, written to them, saying what "
            + "they let an app do: [assembly: AccessWord(\"member\", \"<YourLine>\")] (dotnet levee explain LEVEE154)", Message(refused));
    }

    [Fact]
    public async Task A_line_for_no_word_is_fixed_with_the_word_its_operations_declare()
    {
        var output = await Probe.CompileAsync("Contracts", Contracts("Notes", """[assembly: AccessWord(" ", "Read your team's notes.")]"""), "App.Notes.Contracts", Levee);

        var refused = Assert.Single(output.Errors);
        Assert.Contains("it names no word. Fix: one line, written to them, saying what they let an app do: [assembly: AccessWord(\"<your.access>\", \"<YourLine>\")]",
            Message(refused), StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_internal_operations_word_is_described_for_the_composition_and_left_out_of_the_clients_catalog()
    {
        var described = await Probe.CompileAsync("Contracts", Contracts("Notes", """
            [assembly: AccessWord("member", "Read your team's notes.")]
            [assembly: AccessWord("platform", "Sweep every team's notes.")]
            """) + """
            [Operation("notes.sweep", "platform", Platform = true, Internal = true)]
            public sealed record SweepNotes : IOperation<int>;
            """, "App.Notes.Contracts", Levee);

        Assert.Empty(described.Errors);
        Assert.DoesNotContain("platform", described.Generated("Levee.Contracts.g.cs"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_word_two_projects_share_is_described_once_and_the_composition_carries_its_line()
    {
        var notes = await Probe.CompileAsync("Contracts", Contracts("Notes", """[assembly: AccessWord("member", "Read your team's notes and bills.")]"""), "App.Notes.Contracts", Levee);
        var bills = await Probe.CompileAsync("Contracts", Contracts("Bills", ""), "App.Bills.Contracts", Levee);
        var application = await Probe.CompileAsync("Application", Handler("Notes") + "\n" + Handler("Bills"), "App.Application", Levee, GeneratorTests.Di, notes.Reference(), bills.Reference());
        var composition = await Probe.CompileAsync("Composition", Wiring, "App.Composition", Levee, GeneratorTests.Di, GeneratorTests.Configuration,
            notes.Reference(), bills.Reference(), application.Reference());

        Assert.Empty(bills.Errors);
        Assert.Empty(composition.Errors);
        Assert.Contains("""{ new("member", "Read your team's notes and bills.") }""", composition.Generated("Levee.Composition.g.cs"), StringComparison.Ordinal);
        // A project's own lines alone: its metadata accounts for every line its catalog holds.
        Assert.DoesNotContain("words:", bills.Generated("Levee.Contracts.g.cs"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_word_two_projects_each_describe_is_refused_where_they_are_composed()
    {
        var notes = await Probe.CompileAsync("Contracts", Contracts("Notes", """[assembly: AccessWord("member", "Read your team's notes.")]"""), "App.Notes.Contracts", Levee);
        var bills = await Probe.CompileAsync("Contracts", Contracts("Bills", """[assembly: AccessWord("member", "Read your team's bills.")]"""), "App.Bills.Contracts", Levee);
        var application = await Probe.CompileAsync("Application", Handler("Notes") + "\n" + Handler("Bills"), "App.Application", Levee, GeneratorTests.Di, notes.Reference(), bills.Reference());
        var composition = await Probe.CompileAsync("Composition", Wiring, "App.Composition", Levee, GeneratorTests.Di, GeneratorTests.Configuration,
            notes.Reference(), bills.Reference(), application.Reference());

        var refused = Assert.Single(composition.Errors);
        Assert.Equal("LEVEE154", refused.Id);
        Assert.StartsWith("The access word 'member' is described in App.Bills.Contracts and App.Notes.Contracts, and a person consenting reads one line for it.",
            Message(refused), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_referenced_projects_lines_are_judged_where_they_are_composed()
    {
        var contracts = await Probe.CompileAsync("Contracts", Contracts("Notes", """
            [assembly: AccessWord("member", "Read your team's notes.")]
            [assembly: AccessWord("member", "Read and write your team's notes.")]
            """), "App.Notes.Contracts", Levee);
        var application = await Probe.CompileAsync("Application", Handler("Notes"), "App.Application", Levee, GeneratorTests.Di, contracts.Reference());
        var composition = await Probe.CompileAsync("Composition", Wiring, "App.Composition", Levee, GeneratorTests.Di, GeneratorTests.Configuration,
            contracts.Reference(), application.Reference());

        var refused = Assert.Single(composition.Errors);
        Assert.StartsWith("The access word 'member' is described 2 times in App.Notes.Contracts", Message(refused), StringComparison.Ordinal);
        Assert.DoesNotContain("words:", composition.Generated("Levee.Composition.g.cs"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_tool_composes_the_lines_of_what_it_composes()
    {
        var contracts = await Probe.CompileAsync("Contracts", Contracts("Notes", """[assembly: AccessWord("member", "Read your team's notes.")]"""), "App.Notes.Contracts", Levee);
        var application = await Probe.CompileAsync("Application", Handler("Notes"), "App.Application", Levee, GeneratorTests.Di, contracts.Reference());
        var tool = await Probe.CompileAsync(new Probe.Settings("Tool", Exe: true), "internal static class Program { private static void Main() { } }", "App.Tool",
            Levee, GeneratorTests.Di, GeneratorTests.Configuration, contracts.Reference(), application.Reference());

        Assert.Empty(tool.Errors);
        Assert.Contains("""{ new("member", "Read your team's notes.") }""", tool.Generated("Levee.Composition.g.cs"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_tests_own_lines_go_into_its_part_of_the_catalog_and_an_operation_beside_one_still_needs_its_handler()
    {
        var contracts = await Probe.CompileAsync("Contracts", Contracts("Notes", ""), "App.Notes.Contracts", Levee);
        var application = await Probe.CompileAsync("Application", Handler("Notes"), "App.Application", Levee, GeneratorTests.Di, contracts.Reference());
        var composition = await Probe.CompileAsync("Composition", Wiring, "App.Composition", Levee, GeneratorTests.Di, GeneratorTests.Configuration,
            contracts.Reference(), application.Reference());
        MetadataReference[] references = [Levee, GeneratorTests.Di, GeneratorTests.Configuration, contracts.Reference(), application.Reference(), composition.Reference()];

        // Held to no declared outcome (LEVEE127): what this proves is the test's part of the catalog.
        var secondary = new Probe.Settings("PipelineTest", new Dictionary<string, string> { ["LeveeSecondaryTests"] = "true" });
        var handled = await Probe.CompileAsync(secondary, Contracts("Probes", """[assembly: AccessWord("probe", "Run the test's probes.")]""", access: "probe")
            + "\n" + Handler("Probes"), "App.Tests", references);
        var unhandled = await Probe.CompileAsync(secondary, Contracts("Probes", """[assembly: AccessWord("probe", "Run the test's probes.")]""", access: "probe"),
            "App.Tests", references);

        Assert.Empty(handled.Errors);
        Assert.Contains("""AddLeveePart(services, Operations, new global::System.Collections.Generic.KeyValuePair<string, string>[] { new("probe", "Run the test's probes.") });""",
            handled.Generated("Levee.TestComposition.g.cs"), StringComparison.Ordinal);
        Assert.Contains("LEVEE101", unhandled.Ids);
    }
}
