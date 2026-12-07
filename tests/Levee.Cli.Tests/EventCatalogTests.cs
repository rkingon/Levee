using System.Text.Json;
using Microsoft.CodeAnalysis;
using View = Levee.Cli.CatalogCommand.OperationView;

namespace Levee.Cli.Tests;

/// <summary>
/// Product events in the published catalog: an operation's event where it isn't its name, and the events the app declares,
/// each compiled with Levee's generator and read as a build is. Downstream reports are keyed by an event's name and read
/// its members, so <c>diff</c> holds both; an app with neither publishes the catalog it always has.
/// </summary>
public sealed class EventCatalogTests
{
    private static string Contracts(string events = "", string create = "", string list = "") => $$"""
        using Levee;
        namespace App;
        public enum Plan { Free, Pro }
        {{create}}
        [Operation("orders.create", "member", Platform = true, Effects = Effects.Write, Idempotency = Idempotency.Conflicts)]
        public sealed record IssueInvoice(Guid Id) : IOperation<int>;
        {{list}}
        [Operation("orders.list", "member", Platform = true)]
        public sealed record ListInvoices : IOperation<int>;
        {{events}}
        """;

    private const string Converted = "[ProductEvent(\"Trial Converted\")] public sealed record TrialConverted(Plan Plan, int Cents);";

    private static IReadOnlyList<CatalogChange> Changes(string was, string now) => CatalogDiff.Between(Generated.Published(was), Generated.Published(now));

    [Fact]
    public void The_catalog_lists_an_operations_event_where_it_isnt_its_name_and_every_declared_event()
    {
        var catalog = Generated.Published(Contracts(Converted, create: "[ProductEvent(\"Invoice Issued\")]", list: "[ProductEvent(Ignore = true)]"));

        Assert.Equal([("orders.create", "Invoice Issued"), ("orders.list", null)], catalog.Operations.Select(o => (o.Name, o.EventName)));
        var converted = Assert.Single(catalog.Events);
        Assert.Equal(("Trial Converted", "App.TrialConverted"), (converted.Name, converted.Type));
        Assert.Equal([new("plan", TypeRef.Parse("App.Plan")), new("cents", TypeRef.Parse("int"))], ((RecordShape)converted.Types["App.TrialConverted"]).Members);
        Assert.Equal(["free", "pro"], ((EnumShape)converted.Types["App.Plan"]).Values);

        var text = CatalogFile.Serialize(catalog);
        Assert.StartsWith("{\n  \"operations\": [\n", text, StringComparison.Ordinal);
        // Beside what it's called by, before the types it reaches.
        Assert.Contains("      \"refusals\": [],\n      \"event\": \"Invoice Issued\",\n      \"types\": {", text, StringComparison.Ordinal);
        Assert.Contains("      \"event\": null,\n", text, StringComparison.Ordinal);
        Assert.Contains("  \"events\": [\n    {\n      \"name\": \"Trial Converted\",\n      \"type\": \"App.TrialConverted\",\n      \"types\": {", text, StringComparison.Ordinal);
        // Read back as written, and the build against its own catalog is no change.
        Assert.Equal(text, CatalogFile.Serialize(CatalogFile.Parse(text, CatalogFile.Name)));
        Assert.Empty(CatalogDiff.Of(text, CatalogFile.Name, catalog));
    }

    private static string Paid(string unit) => Contracts($"[ProductEvent(\"Invoice Paid\")] public sealed record InvoicePaid({unit}decimal Amount);");

    /// <summary>A warehouse reads a number by what it's counted in: a unit said is new, one changed or gone means the same number as something else.</summary>
    [Fact]
    public void A_members_unit_is_published_and_held_by_diff_as_its_type_is()
    {
        var catalog = Generated.Published(Paid("[property: Unit(\"USD\")] "));
        Assert.Equal([new("amount", TypeRef.Parse("decimal"), Unit: "USD")], ((RecordShape)Assert.Single(catalog.Events).Types["App.InvoicePaid"]).Members);
        var text = CatalogFile.Serialize(catalog);
        Assert.Contains("\"unit\": \"USD\"", text, StringComparison.Ordinal);
        Assert.Equal(text, CatalogFile.Serialize(CatalogFile.Parse(text, CatalogFile.Name)));

        var added = Assert.Single(Changes(Paid(""), Paid("[property: Unit(\"USD\")] ")));
        var changed = Assert.Single(Changes(Paid("[property: Unit(\"USD\")] "), Paid("[property: Unit(\"EUR\")] ")));
        var gone = Assert.Single(Changes(Paid("[property: Unit(\"USD\")] "), Paid("")));

        Assert.Equal(("properties.amount is counted in USD now.", false), (added.Message, added.Breaking));
        Assert.True(changed.Breaking);
        Assert.StartsWith("properties.amount is counted in EUR, was USD: a reader downstream built on catalog.json reads it in USD", changed.Message, StringComparison.Ordinal);
        Assert.EndsWith("Fix: keep it counted in USD, [property: Unit(\"USD\")]; a value in another unit is a member of its own.", changed.Message, StringComparison.Ordinal);
        Assert.True(gone.Breaking);
        Assert.StartsWith("properties.amount is no longer said to be counted in USD", gone.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void An_app_with_no_event_renamed_left_out_or_declared_publishes_the_catalog_it_always_has()
    {
        var catalog = Generated.Published(Contracts(create: "[ProductEvent]"));
        var text = CatalogFile.Serialize(catalog);

        Assert.Empty(catalog.Events);
        Assert.All(catalog.Operations, o => Assert.Null(o.Event));
        // The list of its operations, each with the members, in the order, every release before wrote.
        Assert.StartsWith("[\n  {\n", text, StringComparison.Ordinal);
        Assert.DoesNotContain("\"event", text, StringComparison.Ordinal);
        using var written = JsonDocument.Parse(text);
        Assert.All(written.RootElement.EnumerateArray(), o => Assert.Equal(
            ["name", "access", "effects", "idempotency", "platform", "scope", "internal", "streams", "handled", "summary", "type", "result", "replayable", "errors", "refusals", "types"],
            o.EnumerateObject().Select(p => p.Name)));
        // A catalog published before events reads as the same catalog.
        var scaffold = NewApp.Templates("Acme.Billing", global::Levee.Cli.Cli.Version, packageSource: null)["src/Acme.Billing.Host/catalog.json"];
        Assert.Equal(Files.Lf(scaffold), CatalogFile.Serialize(CatalogFile.Parse(scaffold, CatalogFile.Name)));
    }

    [Theory]
    [InlineData("", "[ProductEvent(\"Invoice Issued\")]", true, "its product event is 'Invoice Issued' now, was 'orders.create'")]
    [InlineData("[ProductEvent(\"Invoice Issued\")]", "[ProductEvent(\"Order Created\")]", true, "its product event is 'Order Created' now, was 'Invoice Issued'")]
    [InlineData("[ProductEvent(\"Invoice Issued\")]", "", true, "its product event is 'orders.create' now, was 'Invoice Issued'")]
    [InlineData("", "[ProductEvent(Ignore = true)]", true, "is no product event now (Ignore = true), was 'orders.create'")]
    [InlineData("[ProductEvent(Ignore = true)]", "", false, "is a product event now, 'orders.create'.")]
    [InlineData("[ProductEvent(Ignore = true)]", "[ProductEvent(\"Invoice Issued\")]", false, "is a product event now, 'Invoice Issued'.")]
    public void An_operations_event_renamed_or_left_out_strands_the_reports_keyed_by_it(string was, string now, bool breaking, string message)
    {
        var change = Assert.Single(Changes(Contracts(create: was), Contracts(create: now)));

        Assert.Equal(("orders.create", breaking), (change.Operation, change.Breaking));
        Assert.StartsWith(message, change.Message, StringComparison.Ordinal);
        Assert.Equal(breaking, change.Message.Contains("Fix: ", StringComparison.Ordinal));
    }

    [Fact]
    public void An_internal_read_is_no_event_unless_marked_and_leaving_it_out_strands_no_report()
    {
        const string Was = """
            using Levee;
            namespace App;
            [Operation("keys.check", "anyone", Platform = true, Internal = true)]
            public sealed record CheckKey(string Key) : IOperation<int>;
            """;
        var now = Generated.Published(Was);

        Assert.Null(Assert.Single(now.Operations).EventName);
        Assert.Equal("keys.check", Assert.Single(Generated.Published(Was.Replace("[Operation(", "[ProductEvent]\n[Operation(", StringComparison.Ordinal)).Operations).EventName);
        var published = Generated.Published(Was) with { Operations = [now.Operations[0] with { Event = null }] };
        var change = Assert.Single(CatalogDiff.Between(published, now));
        Assert.False(change.Breaking);
        Assert.Contains("it's an internal read, which the platform sends itself", change.Message, StringComparison.Ordinal);

        // One that was marked an event, by its own name or another, is held as any event's removal.
        foreach (var marked in new[] { "[ProductEvent]", "[ProductEvent(\"Key Checked\")]" })
        {
            var was = Generated.Published(Was.Replace("[Operation(", $"{marked}\n[Operation(", StringComparison.Ordinal));
            Assert.NotNull(Assert.Single(was.Operations).Event);
            Assert.True(Assert.Single(CatalogDiff.Between(was, now)).Breaking);
        }
    }

    [Fact]
    public void A_declared_event_renamed_or_removed_strands_the_reports_keyed_by_it_and_one_added_strands_no_one()
    {
        var renamed = Assert.Single(Changes(Contracts(Converted), Contracts(Converted.Replace("Trial Converted", "Trial Upgraded", StringComparison.Ordinal))));
        Assert.Equal((null, "Trial Converted", true), (renamed.Operation, renamed.Event, renamed.Breaking));
        Assert.StartsWith("renamed 'Trial Upgraded'.", renamed.Message, StringComparison.Ordinal);
        Assert.EndsWith("Fix: keep its name, [ProductEvent(\"Trial Converted\")] on App.TrialConverted.", renamed.Message, StringComparison.Ordinal);
        Assert.Equal("event 'Trial Converted': " + renamed.Message, Diff.Line(renamed));

        var removed = Assert.Single(Changes(Contracts(Converted), Contracts()));
        Assert.Equal(("Trial Converted", true), (removed.Event, removed.Breaking));
        Assert.StartsWith("removed.", removed.Message, StringComparison.Ordinal);

        Assert.Equal(new CatalogChange(null, false, "added.", "Trial Converted"), Assert.Single(Changes(Contracts(), Contracts(Converted))));
    }

    [Theory]
    [InlineData("Plan Plan, int Cents", "Plan Plan, long Cents", true, "properties.cents is long, was int: a reader downstream built on catalog.json reads the old one")]
    [InlineData("Plan Plan, int Cents", "Plan Plan, int Cents, string? Coupon = null", false, "properties.coupon is new, with a default.")]
    [InlineData("Plan Plan, int Cents", "Plan Plan, int Cents, string Coupon", true, "properties.coupon is new and required: an event the audit kept before (delivered after the deploy) is without it, and it's required")]
    [InlineData("Plan Plan, int Cents", "Plan Plan", true, "properties.cents is gone: a reader downstream built on catalog.json requires it, and it isn't answered")]
    [InlineData("Plan Plan, int Cents", "Plan? Plan, int Cents", true, "properties.plan now takes null: a reader downstream built on catalog.json refuses the null it may be answered now")]
    public void A_declared_events_members_are_held_as_an_operations_result_is(string was, string now, bool breaking, string message)
    {
        var change = Assert.Single(Changes(Contracts($"[ProductEvent] public sealed record TrialConverted({was});"), Contracts($"[ProductEvent] public sealed record TrialConverted({now});")));

        Assert.Equal(("TrialConverted", breaking), (change.Event, change.Breaking));
        Assert.StartsWith(message, change.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_value_added_to_an_enum_a_declared_event_carries_strands_what_reads_it()
    {
        var change = Assert.Single(Changes(Contracts(Converted), Contracts(Converted).Replace("Plan { Free, Pro }", "Plan { Free, Pro, Team }", StringComparison.Ordinal)));

        Assert.True(change.Breaking);
        Assert.StartsWith("properties.plan has team now: a reader downstream built on catalog.json can't read team", change.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_declared_events_member_removed_leaves_its_name_retired_as_an_operations_does()
    {
        var was = Contracts("[ProductEvent] public sealed record TrialConverted(Plan Plan, int Cents = 0);");
        var gone = Contracts("[ProductEvent] public sealed record TrialConverted(Plan Plan);");
        var retired = Contracts("[ProductEvent] [Retired(\"cents\")] public sealed record TrialConverted(Plan Plan);");

        var unretired = Assert.Single(Changes(was, gone));
        Assert.True(unretired.Breaking);
        Assert.EndsWith("Fix: retire its name, [Retired(\"cents\")] on App.TrialConverted, so nothing takes it again with another shape.", unretired.Message, StringComparison.Ordinal);
        Assert.Equal(new CatalogChange(null, false, "properties.cents is gone, its name retired.", "TrialConverted"), Assert.Single(Changes(was, retired)));
        Assert.Contains(Changes(retired, gone), c => c.Breaking && c.Message.StartsWith("properties no longer retires cents", StringComparison.Ordinal));
    }

    private static View Ping() => new("health.ping", "anyone", Effects.Read, Idempotency.Safe, Platform: false, OperationScope.Unscoped, Internal: false, Streams: false,
        Handled: true, "Answers.", "App.Ping", TypeRef.Parse("int"), Replayable: true, [], [],
        new Dictionary<string, TypeShape>(StringComparer.Ordinal) { ["App.Ping"] = new RecordShape([]) });

    private static CatalogCommand.EventView Sent() => new("First Invoice Sent", "App.FirstInvoiceSent",
        new Dictionary<string, TypeShape>(StringComparer.Ordinal) { ["App.FirstInvoiceSent"] = new RecordShape([new("cents", TypeRef.Parse("int"))]) });

    [Theory]
    [InlineData("\"name\": \"First Invoice Sent\"", "\"name\": \"First Invoice Sent\", \"color\": \"red\"", "color")]
    [InlineData("\"type\": \"App.FirstInvoiceSent\"", "\"type\": \"App.Gone\"", "the event First Invoice Sent names App.Gone, which its types don't describe")]
    [InlineData("\"members\": [\n", "\"members\": [null, \n", "the event First Invoice Sent: its type App.FirstInvoiceSent holds null")]
    [InlineData("\"event\": \"Pinged\"", "\"event\": \"\"", "An operation's event is the name it goes by, never empty")]
    [InlineData("\"events\": [\n", "\"events\": [null, \n", "an event is null")]
    public void One_edited_by_hand_into_something_else_is_refused(string from, string to, string why)
    {
        var text = CatalogFile.Serialize(new([Ping() with { Event = new("Pinged") }], [Sent()]));
        Assert.Contains(from, text, StringComparison.Ordinal);

        var refused = Assert.Throws<CliException>(() => CatalogFile.Parse(text.Replace(from, to, StringComparison.Ordinal), CatalogFile.Name));

        Assert.Contains(why, refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void One_naming_an_event_twice_or_an_event_that_isnt_a_record_is_refused()
    {
        var twice = Assert.Throws<CliException>(() => CatalogFile.Parse(CatalogFile.Serialize(new([Ping()], [Sent(), Sent()])), CatalogFile.Name));
        var valued = Sent() with { Types = new Dictionary<string, TypeShape>(StringComparer.Ordinal) { ["App.FirstInvoiceSent"] = new EnumShape(["sent"]) } };
        var unrecorded = Assert.Throws<CliException>(() => CatalogFile.Parse(CatalogFile.Serialize(new([Ping()], [valued])), CatalogFile.Name));

        Assert.Contains("the event First Invoice Sent is in it twice", twice.Message, StringComparison.Ordinal);
        Assert.Contains("the event First Invoice Sent's type App.FirstInvoiceSent isn't a record", unrecorded.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_host_publishes_the_events_of_the_contracts_it_serves_not_of_one_it_only_calls()
    {
        using var build = new Generated();
        List<MetadataReference> framework = [.. Generated.Framework(Generated.Runtime), .. build.Levee()];
        var contracts = build.Compile("Contracts", "App.Contracts", framework, Generated.Usings, """
            using Levee;
            namespace App;
            [Operation("notes.ping", "member", Platform = true)] public sealed record Ping() : IOperation<int>;
            [ProductEvent("Note Pinged")] public sealed record Pinged(int Count);
            """);
        var remote = build.Compile("Contracts", "Remote.Contracts", framework, Generated.Usings, """
            using Levee;
            namespace Remote;
            [Operation("remote.ping", "member", Platform = true)] public sealed record Ping() : IOperation<int>;
            [ProductEvent("Remote Pinged")] public sealed record Pinged(int Count);
            """);
        var application = build.Compile("Application", "App.Application", [.. framework, MetadataReference.CreateFromFile(contracts)], Generated.Usings, """
            using Levee;
            namespace App;
            public sealed class PingHandler : IOperationHandler<Ping, int>
            {
                public Task<Result<int>> HandleAsync(Ping operation, OperationContext context, CancellationToken ct)
                {
                    context.Track(new Pinged(1));
                    return Task.FromResult(Result<int>.Success(1));
                }
            }
            """);
        var composition = build.Compile("Composition", "App.Composition", [.. framework, MetadataReference.CreateFromFile(contracts), MetadataReference.CreateFromFile(application)],
            Generated.Usings, "namespace App; internal static class Wiring;");
        var host = build.Compile("Host", "App.Host", [.. framework, MetadataReference.CreateFromFile(composition), MetadataReference.CreateFromFile(remote)],
            Generated.Usings, "namespace App; public static class Calls { public static System.Type Served => typeof(Levee.Generated.LeveeComposition); public static System.Type Remote => typeof(Remote.Ping); }");

        Assert.Equal(["Note Pinged"], CatalogCommand.Read(host).Events.Select(e => e.Name));
        Assert.Equal(["Note Pinged"], CatalogCommand.Read(build.Directory).Events.Select(e => e.Name));
    }

    [Fact]
    public void Where_nothing_composes_the_catalog_is_every_event_its_assemblies_declare()
    {
        using var build = new Generated();
        List<MetadataReference> framework = [.. Generated.Framework(Generated.Runtime), .. build.Levee()];
        build.Compile("Contracts", "App.Contracts", framework, Generated.Usings, "using Levee; namespace App; [ProductEvent(\"Note Pinged\")] public sealed record Pinged(int Count);");
        build.Compile("Contracts", "Other.Contracts", framework, Generated.Usings, "using Levee; namespace Other; [ProductEvent(\"Note Pinged\")] public sealed record Pinged(int Count);");

        var refused = Assert.Throws<CliException>(() => CatalogCommand.Read(build.Directory));

        Assert.StartsWith("App.Pinged and Other.Pinged are each the product event Note Pinged, so downstream can't tell them apart. Fix: ", refused.Message, StringComparison.Ordinal);
    }
}
