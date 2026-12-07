using Catalog = Levee.Cli.CatalogCommand.CatalogView;
using Tested = Levee.Cli.CatalogCommand.TestedView;
using OperationTested = Levee.Cli.CatalogCommand.OperationTested;
using Assertion = Levee.Cli.CatalogCommand.Assertion;
using View = Levee.Cli.CatalogCommand.OperationView;

namespace Levee.Cli.Tests;

/// <summary>What the app's tests assert, as the catalog unions it and diff holds it: coverage that drops is a change that fails.</summary>
public sealed class CatalogTestedTests
{
    private static readonly Dictionary<string, TypeShape> Shapes = new(StringComparer.Ordinal)
    {
        ["App.Place"] = new RecordShape([new("tenant", TypeRef.Parse("string"), null)]),
        ["App.Placed"] = new RecordShape([new("id", TypeRef.Parse("Guid"), null)]),
    };

    private static View Op(string name = "orders.place", string type = "App.Place") =>
        new(name, "member", Effects.Write, Idempotency.Conflicts, Platform: false, OperationScope.Input, Internal: false, Streams: false, Handled: true, "Places an order.", type,
            TypeRef.Parse("App.Placed"), Replayable: true, ["orders.closed", "sent"], ["access.denied"], Shapes);

    private static Catalog Built(params Assertion[] assertions)
    {
        var catalog = new Catalog([Op()], []) { Maps = [new("acme", "parts.find", 200), new("acme", "parts.find", 404)] };
        return catalog with { Tested = CatalogCommand.Tested(catalog, assertions) };
    }

    private static readonly Assertion[] Everything =
    [
        new("sent", "orders.place", "App.Place"),
        new("asserted", "orders.place", "App.Place", "orders.closed"),
        new("asserted", "orders.place", "App.Place", "sent"),
        new("answered", "acme", Status: 200),
        new("answered", "acme", Status: 404),
    ];

    [Fact]
    public void Every_test_projects_assertions_count_once_each_and_nothing_the_build_doesnt_declare()
    {
        var tested = Built([.. Everything, .. Everything,
            new("sent", "orders.place", "Other.Place"), new("asserted", "orders.place", "App.Place", "orders.unknown"), new("answered", "acme", Status: 503),
            new("answered", "other", Status: 200)]).Tested!;

        var place = Assert.Single(tested.Operations);
        Assert.Equal(("orders.place", true), (place.Key, place.Value.Sent));
        Assert.Equal(["orders.closed", "sent"], place.Value.Codes);
        Assert.Equal([200, 404], Assert.Single(tested.Vendors).Value);
    }

    [Fact]
    public void Its_tested_section_is_written_and_read_back_a_send_apart_from_a_code_named_sent()
    {
        var built = Built(Everything);

        var written = CatalogFile.Serialize(built);

        Assert.Contains("\"sent\": true", written, StringComparison.Ordinal);
        Assert.Equal(written, CatalogFile.Serialize(CatalogFile.Parse(written, "catalog.json") with { Maps = built.Maps }));
        Assert.Throws<CliException>(() => CatalogFile.Parse(written.Replace("\"orders.closed\",", "\"sent\",", StringComparison.Ordinal), "catalog.json"));
    }

    [Fact]
    public void Every_test_gone_drops_each_outcome_still_declared_and_fails_the_diff()
    {
        var changes = CatalogDiff.Between(Built(Everything), Built());

        Assert.All(changes, c => Assert.True(c.Untested && !c.Breaking));
        Assert.Equal([
            "orders.place: no test sends it through the dispatcher now, as one did. Fix: send Place in a test again, and assert what it answers.",
            "orders.place: no test asserts it fails with orders.closed now, as one did. Fix: assert it again, Outcomes.Failed(<yourSend>, ErrorKind.<YourKind>, \"orders.closed\"), on the result of sending Place.",
            "orders.place: no test asserts it fails with sent now, as one did. Fix: assert it again, Outcomes.Failed(<yourSend>, ErrorKind.<YourKind>, \"sent\"), on the result of sending Place.",
            "acme's 200: no test answers it on acme's wire now, as one did. Fix: answer it again, <yourWire>.Answers((HttpStatusCode)200), on the wire AddLeveeVendorWire(\"acme\") returned.",
            "acme's 404: no test answers it on acme's wire now, as one did. Fix: answer it again, <yourWire>.Answers((HttpStatusCode)404), on the wire AddLeveeVendorWire(\"acme\") returned.",
        ], changes.Select(Diff.Line));
    }

    [Fact]
    public void An_outcome_no_longer_declared_is_no_coverage_dropped()
    {
        var built = Built(Everything) with { Operations = [Op() with { Errors = ["orders.closed"] }] };
        built = built with { Maps = [new("acme", "parts.find", 200)] };

        var changes = CatalogDiff.Between(Built(Everything), built with { Tested = CatalogCommand.Tested(built, Everything) });

        Assert.DoesNotContain(changes, c => c.Untested);
    }

    [Fact]
    public void A_status_an_adapter_built_before_LeveeMaps_says_nothing_of_is_named_as_unverifiable()
    {
        var built = Built() with { Maps = [], Unmapped = ["App.Adapters"] };

        var change = Assert.Single(CatalogDiff.Between(Built(Everything), built with { Tested = CatalogCommand.Tested(built, []) }), c => c.Message.StartsWith("acme's 200", StringComparison.Ordinal));

        Assert.True(change.Untested);
        Assert.Contains("App.Adapters was built before Levee published what its vendor actions read", change.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Coverage_gained_is_a_change_recorded_as_any_is_and_none_published_against_a_build_that_read_no_tests_is_none()
    {
        var gained = CatalogDiff.Between(Built(), Built(Everything));

        Assert.Equal(5, gained.Count);
        Assert.All(gained, c => Assert.False(c.Untested || c.Breaking));
        Assert.Empty(CatalogDiff.Between(Built(Everything), Built(Everything) with { Tested = null }));
    }

    [Fact]
    public void A_scaffolds_catalog_published_still_names_its_test_deleted()
    {
        var placeholder = NewApp.Placeholders[^1]("Acme.Billing");
        var published = CatalogFile.Parse(placeholder, "catalog.json");
        var built = published with { Tested = new Tested(new Dictionary<string, OperationTested>(), new Dictionary<string, IReadOnlyList<int>>()) };

        var changes = CatalogDiff.Of(placeholder, "catalog.json", built);

        Assert.Contains(changes, c => c.Untested && c.Operation == "health.ping");
    }
}
