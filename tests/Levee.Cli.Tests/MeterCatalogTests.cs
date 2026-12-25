using Microsoft.CodeAnalysis;
using MeterView = Levee.Cli.CatalogCommand.MeterView;

namespace Levee.Cli.Tests;

/// <summary>
/// The meters an app's adapters declare, in the published catalog: what a report downstream and the <c>levee.usage</c>
/// metric are keyed by, so <c>diff</c> holds one removed or re-united as it holds a product event renamed.
/// </summary>
public sealed class MeterCatalogTests
{
    private const string Contracts = """
        namespace App;
        [Operation("drafts.read", "member", Platform = true, Internal = false)] public sealed record ReadDrafts : IOperation<int>;
        """;

    /// <summary>The catalog of a build whose Adapter project declares <paramref name="adapter"/>'s meters.</summary>
    private static CatalogCommand.CatalogView Published(string adapter)
    {
        using var build = new Generated();
        List<MetadataReference> framework = [.. Generated.Framework(Generated.Runtime), .. build.Levee()];
        var contracts = build.Compile("Contracts", "App.Contracts", framework, Generated.Usings, "using Levee;\n" + Contracts);
        build.Compile("Application", "App.Application", [.. framework, MetadataReference.CreateFromFile(contracts)], Generated.Usings, """
            using Levee;
            namespace App;
            public sealed class ReadDraftsHandler : IOperationHandler<ReadDrafts, int>
            {
                public Task<Result<int>> HandleAsync(ReadDrafts operation, OperationContext context, CancellationToken ct) => Task.FromResult<Result<int>>(1);
            }
            """);
        build.Compile("Adapter", "App.Adapters", framework, Generated.Usings, "using Levee;\nnamespace App.Adapters;\n" + adapter);
        return CatalogCommand.Read(build.Directory);
    }

    private const string Assistant = """
        [Meter("assistant.tokens.input", "{token}")]
        [Meter("assistant.cost", "USD", Recorded = true)]
        internal sealed class CliAssistant;
        """;

    [Fact]
    public void Each_meter_is_published_by_name_with_its_unit_and_whether_its_recorded()
    {
        var catalog = Published(Assistant);

        Assert.Equal([new MeterView("assistant.cost", "USD", Recorded: true), new MeterView("assistant.tokens.input", "{token}")], catalog.Meters);
        var text = CatalogFile.Serialize(catalog);
        Assert.Contains("\"meters\": [", text, StringComparison.Ordinal);
        Assert.Equal(text, CatalogFile.Serialize(CatalogFile.Parse(text, CatalogFile.Name)));
        Assert.Empty(CatalogDiff.Of(text, CatalogFile.Name, catalog));
    }

    [Fact]
    public void Two_classes_declaring_one_meter_alike_publish_it_once_and_unalike_are_refused_as_the_host_would_refuse_to_start()
    {
        var alike = Published(Assistant + """
            [Meter("assistant.cost", "USD", Recorded = true)]
            internal sealed class Pricing;
            """);
        var unalike = Assert.Throws<CliException>(() => Published(Assistant + """
            [Meter("assistant.cost", "EUR", Recorded = true)]
            internal sealed class Pricing;
            """));

        Assert.Equal(2, alike.Meters.Count);
        Assert.Contains("The meter assistant.cost is declared unalike by", unalike.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_meter_removed_or_reunited_breaks_a_report_keyed_by_it_and_one_added_or_recorded_now_doesnt()
    {
        var was = Published(Assistant);

        var removed = CatalogDiff.Between(was, Published("""[Meter("assistant.cost", "USD", Recorded = true)] internal sealed class CliAssistant;"""));
        var reunited = CatalogDiff.Between(was, Published("""
            [Meter("assistant.tokens.input", "{kilotoken}")]
            [Meter("assistant.cost", "USD", Recorded = true)]
            internal sealed class CliAssistant;
            """));
        var changed = CatalogDiff.Between(was, Published("""
            [Meter("assistant.tokens.input", "{token}", Recorded = true)]
            [Meter("assistant.tokens.output", "{token}")]
            [Meter("assistant.cost", "USD", Recorded = true)]
            internal sealed class CliAssistant;
            """));

        var gone = Assert.Single(removed);
        Assert.Equal(("assistant.tokens.input", true), (gone.Meter, gone.Breaking));
        Assert.Contains("Fix: keep declaring it, [Meter(\"assistant.tokens.input\", \"{token}\")]", gone.Message, StringComparison.Ordinal);
        Assert.True(Assert.Single(reunited).Breaking);
        Assert.Contains("its unit is {kilotoken} now, was {token}", reunited[0].Message, StringComparison.Ordinal);
        Assert.Equal([("assistant.tokens.input", false), ("assistant.tokens.output", false)], changed.Select(c => (c.Meter, c.Breaking)));
    }

    [Fact]
    public void Meters_added_apart_on_two_branches_are_both_kept()
    {
        var @base = new CatalogCommand.CatalogView([]) { Meters = [new MeterView("assistant.cost", "USD", true)] };
        var ours = @base with { Meters = [new MeterView("assistant.cost", "USD", true), new MeterView("assistant.tokens.input", "{token}")] };
        var theirs = @base with { Meters = [new MeterView("assistant.cost", "USD", true), new MeterView("assistant.tokens.output", "{token}")] };

        var (merged, conflicts) = CatalogMerge.Merge(@base, ours, theirs);

        Assert.Empty(conflicts);
        Assert.Equal(["assistant.cost", "assistant.tokens.input", "assistant.tokens.output"], merged!.Meters.Select(m => m.Name));
    }
}
