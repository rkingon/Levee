using View = Levee.Cli.CatalogCommand.OperationView;

namespace Levee.Cli.Tests;

/// <summary>
/// Each change the contract diff tells apart, published against built: one that strands a caller built on the published
/// catalog (or a job queued under it), and one that doesn't, from each side of the wire. <see cref="WireTests"/> proves the
/// wire does what each rests on.
/// </summary>
public sealed class CatalogDiffTests
{
    private static TypeRef T(string type) => TypeRef.Parse(type);

    private static MemberShape M(string name, string type, string? @default = null) => new(name, T(type), @default is null ? null : new WireValue(@default));

    private static RecordShape R(params MemberShape[] members) => new(members);

    private static readonly Dictionary<string, TypeShape> Shapes = new(StringComparer.Ordinal)
    {
        ["App.Place"] = R(M("tenant", "string"), M("note", "string?", @default: "null"), M("size", "int"), M("tier", "App.Tier"), M("pay", "App.Pay"),
            M("zip", "App.Zip"), M("lines", "list<App.Line?>"), M("folder", "App.Folder")),
        ["App.Placed"] = R(M("id", "Guid"), M("note", "string?"), M("total", "int", @default: "0"), M("level", "App.Level"), M("card", "App.Paid")),
        ["App.Line"] = R(M("sku", "int")),
        ["App.Folder"] = R(M("name", "string"), M("parent", "App.Folder?", @default: "null")),
        ["App.Tier"] = new EnumShape(["free", "pro"]),
        ["App.Level"] = new EnumShape(["free", "pro"]),
        ["App.Paid"] = new ChoiceShape([new(new("card", null), T("App.Card"))]),
        ["App.Pay"] = new ChoiceShape([new(new("card", null), T("App.Card"))]),
        ["App.Card"] = R(M("last4", "string")),
        ["App.Zip"] = new ValueShape(T("string"), null, "^[0-9]{5}$"),
    };

    private static View Op(string name = "orders.place", string type = "App.Place") =>
        new(name, "member", Effects.Write, Idempotency.Conflicts, Platform: false, OperationScope.Input, Internal: false, Streams: false, Handled: true, "Places an order.", type, T("App.Placed"),
            ["orders.closed"], ["access.denied"], Shapes);

    private static Dictionary<string, TypeShape> With(string type, TypeShape shape) => new(Shapes, StringComparer.Ordinal) { [type] = shape };

    private static RecordShape Place(Func<List<MemberShape>, IEnumerable<MemberShape>> change) => new([.. change([.. ((RecordShape)Shapes["App.Place"]).Members])]);

    private static RecordShape Placed(Func<List<MemberShape>, IEnumerable<MemberShape>> change) => new([.. change([.. ((RecordShape)Shapes["App.Placed"]).Members])]);

    private static IEnumerable<MemberShape> Replace(List<MemberShape> members, string name, MemberShape with) => members.Select(m => m.Name == name ? with : m);

    /// <summary>Each case: the operation the build serves, against <see cref="Op"/> published.</summary>
    private static readonly Dictionary<string, Func<View, View>> Built = new()
    {
        ["an input member, new and required"] = o => o with { Types = With("App.Place", Place(m => [.. m, M("priority", "int")])) },
        ["an input member, new with a default"] = o => o with { Types = With("App.Place", Place(m => [.. m, M("priority", "int", @default: "1")])) },
        ["an input member, gone"] = o => o with { Types = With("App.Place", Place(m => m.Where(x => x.Name != "note"))) },
        ["an input member, now required"] = o => o with { Types = With("App.Place", Place(m => Replace(m, "note", M("note", "string?")))) },
        ["an input member, now with a default"] = o => o with { Types = With("App.Place", Place(m => Replace(m, "size", M("size", "int", @default: "1")))) },
        ["an input member, no longer taking null"] = o => o with { Types = With("App.Place", Place(m => Replace(m, "note", M("note", "string", @default: "null")))) },
        ["an input member, with another default"] = o => o with { Types = With("App.Place", Place(m => Replace(m, "note", M("note", "string?", @default: "\"none\"")))) },
        ["an input member, now taking null"] =o => o with { Types = With("App.Place", Place(m => Replace(m, "tenant", M("tenant", "string?")))) },
        ["an input member, of another type"] = o => o with { Types = With("App.Place", Place(m => Replace(m, "size", M("size", "long")))) },
        ["an input member, renamed only in case"] = o => o with { Types = With("App.Place", Place(m => Replace(m, "tenant", M("Tenant", "string")))) },
        ["an input member's own member, gone"] = o => o with { Types = With("App.Line", R()) },
        ["an input enum, without a value"] = o => o with { Types = With("App.Tier", new EnumShape(["free"])) },
        ["an input enum, with a value"] = o => o with { Types = With("App.Tier", new EnumShape(["free", "pro", "team"])) },
        ["an input choice, without a case"] = o => o with { Types = With("App.Place", Place(m => Replace(m, "pay", M("pay", "App.Pay2")))).And("App.Pay2", new ChoiceShape([])) },
        ["a value object, held to another pattern"] = o => o with { Types = With("App.Zip", new ValueShape(T("string"), null, "^[0-9]{9}$")) },
        ["a value object, as the scalar it writes"] = o => o with { Types = With("App.Place", Place(m => Replace(m, "tenant", M("tenant", "App.Tenant")))).And("App.Tenant", new ValueShape(T("string"), null, null)) },
        ["a record that holds itself, unchanged"] = o => o with { Types = With("App.Folder", R(M("name", "string"), M("parent", "App.Folder?", @default: "null"))) },
        ["a result member, new without a default"] = o => o with { Types = With("App.Placed", Placed(m => [.. m, M("eta", "DateOnly")])) },
        ["a result member, new with a default"] = o => o with { Types = With("App.Placed", Placed(m => [.. m, M("eta", "DateOnly?", @default: "null")])) },
        ["a result member without a default, gone"] = o => o with { Types = With("App.Placed", Placed(m => m.Where(x => x.Name != "id"))) },
        ["a result member with a default, gone"] = o => o with { Types = With("App.Placed", Placed(m => m.Where(x => x.Name != "total"))) },
        ["a result member, with another default"] = o => o with { Types = With("App.Placed", Placed(m => Replace(m, "total", M("total", "int", @default: "5")))) },
        ["a result member, now maybe null"] =o => o with { Types = With("App.Placed", Placed(m => Replace(m, "id", M("id", "Guid?")))) },
        ["a result member, never null now"] = o => o with { Types = With("App.Placed", Placed(m => Replace(m, "note", M("note", "string")))) },
        ["a result member, without its default now"] = o => o with { Types = With("App.Placed", Placed(m => Replace(m, "total", M("total", "int")))) },
        ["the result, now maybe null"] = o => o with { Result = T("App.Placed?") },
        ["a result enum, with a value"] = o => o with { Types = With("App.Level", new EnumShape(["free", "pro", "team"])) },
        ["a result enum, without a value"] = o => o with { Types = With("App.Level", new EnumShape(["free"])) },
        ["a result choice, with a case"] = o => o with { Types = With("App.Paid", new ChoiceShape([new(new("card", null), T("App.Card")), new(new(null, 2), T("App.Card"))])) },
        ["a result choice, without a case"] = o => o with { Types = With("App.Paid", new ChoiceShape([])) },
        ["an input choice, with a case"] = o => o with { Types = With("App.Pay", new ChoiceShape([new(new("card", null), T("App.Card")), new(new("cash", null), T("App.Line"))])) },
        ["its access"] = o => o with { Access = "admin" },
        ["its scope"] = o => o with { Scope = OperationScope.Caller },
        ["its streaming"] = o => o with { Streams = true },
        ["internal"] = o => o with { Internal = true },
        ["now writing the world outside"] = o => o with { Effects = Effects.Write | Effects.External },
        ["no longer safe to repeat"] = o => o with { Idempotency = Idempotency.None },
        ["safer to repeat"] = o => o with { Idempotency = Idempotency.Idempotent },
        ["its summary"] = o => o with { Summary = "Places one order." },
        ["an error, no longer declared"] = o => o with { Errors = [] },
        ["an error, newly declared"] = o => o with { Errors = ["orders.closed", "orders.empty"] },
    };

    public static TheoryData<string, bool, string> Cases() => new()
    {
        { "an input member, new and required", true, "input.priority is new and required" },
        { "an input member, new with a default", false, "input.priority is new, with a default" },
        { "an input member, gone", true, "input.note is gone, and the wire refuses a member it doesn't know" },
        { "an input member, now required", true, "input.note is now required" },
        { "an input member, now with a default", false, "input.size now has a default" },
        { "an input member, no longer taking null", true, "input.note no longer takes null" },
        { "an input member, now taking null", false, "input.tenant now takes null" },
        { "an input member, of another type", true, "input.size is long, was int" },
        { "an input member's own member, gone", true, "input.lines[].sku is gone" },
        { "an input enum, without a value", true, "input.tier no longer takes pro" },
        { "an input enum, with a value", false, "input.tier takes team" },
        { "an input choice, without a case", true, "input.pay no longer takes its card case" },
        { "a value object, held to another pattern", true, "input.zip's pattern is '^[0-9]{9}$', was '^[0-9]{5}$'" },
        { "an input member, with another default", true, "input.note defaults to \"none\", was null, so a caller that leaves it out, as before, is sent as something else" },
        { "a result member, new without a default", true, "result.eta is new and required, so an answer the platform kept before it (a key's replay, a process's recorded step) is read back without it" },
        { "a result member, new with a default", false, "result.eta is new, with a default: a client skips an answer's member it doesn't know, and an answer kept before it reads it as its default." },
        { "a result member, with another default", false, "result.total defaults to 5, was 0: an answer writes every member, so its default is never read." },
        { "a result member without a default, gone", true, "result.id is gone, and a client built on catalog.json requires it" },
        { "a result member with a default, gone", false, "result.total is gone: a client fills in its default" },
        { "a result member, now maybe null", true, "result.id may now be null" },
        { "a result member, never null now", false, "result.note is never null now" },
        { "a result member, without its default now", false, "result.total no longer has a default: an answer writes every member" },
        { "the result, now maybe null", true, "result may now be null" },
        { "a result enum, with a value", true, "result.level may now be team" },
        { "a result enum, without a value", false, "result.level is never pro now" },
        { "a result choice, with a case", true, "result.card may now be its 2 case" },
        { "a result choice, without a case", false, "result.card is never its card case now" },
        { "an input choice, with a case", false, "input.pay takes a cash case" },
        { "its access", true, "access is 'admin', was 'member'" },
        { "its scope", true, "scoped by caller, was input" },
        { "its streaming", true, "now a subscription, and was answered once" },
        { "internal", true, "now internal, so no client can call it" },
        { "now writing the world outside", true, "declares write|external (conflicts), was write (conflicts): a repeat is less safe" },
        { "no longer safe to repeat", true, "declares write (none), was write (conflicts): a repeat is less safe" },
        { "safer to repeat", false, "declares write (idempotent), was write (conflicts): a repeat is at least as safe" },
        { "its summary", false, "its summary changed." },
        { "an error, no longer declared", true, "no longer declares orders.closed" },
        { "an error, newly declared", false, "declares orders.empty" },
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public void A_change_strands_a_caller_or_doesnt_as_the_wire_says(string change, bool breaking, string message)
    {
        var found = Assert.Single(CatalogDiff.Between([Op()], [Built[change](Op())]));

        Assert.Equal(("orders.place", breaking), (found.Operation, found.Breaking));
        Assert.StartsWith(message, found.Message, StringComparison.Ordinal);
        Assert.Equal(breaking, found.Message.Contains("Fix: ", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("an input member, renamed only in case")]
    [InlineData("a value object, as the scalar it writes")]
    [InlineData("a record that holds itself, unchanged")]
    public void What_the_wire_reads_the_same_is_no_change(string change) =>
        Assert.Empty(CatalogDiff.Between([Op()], [Built[change](Op())]));

    [Fact]
    public void An_operation_removed_or_renamed_strands_whoever_calls_it_by_name_and_one_added_strands_no_one()
    {
        var changes = CatalogDiff.Between([Op(), Op("orders.cancel", type: "App.Cancel")], [Op(), Op("orders.cancel_one", type: "App.Cancel"), Op("orders.track", type: "App.Track")]);

        Assert.Equal([("orders.cancel", true), ("orders.track", false)], changes.Select(c => (c.Operation!, c.Breaking)));
        Assert.StartsWith("renamed orders.cancel_one.", changes[0].Message, StringComparison.Ordinal);
        Assert.StartsWith("removed.", Assert.Single(CatalogDiff.Between([Op(), Op("orders.track", type: "App.Track")], [Op()])).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_record_both_sides_carry_with_a_new_required_member_strands_who_sends_it_and_what_was_kept()
    {
        var shared = Op() with { Types = With("App.Placed", Placed(m => [.. m, M("line", "App.Line")])) };

        var changes = CatalogDiff.Between([shared], [shared with { Types = new Dictionary<string, TypeShape>(shared.Types) { ["App.Line"] = R(M("sku", "int"), M("qty", "int")) } }]);

        Assert.Equal([("input.lines[].qty is new and required", true), ("result.line.qty is new and required", true)],
            changes.Select(c => (c.Message.Split(',')[0], c.Breaking)));
    }

    [Fact]
    public void A_type_both_sides_carry_is_judged_from_each()
    {
        var shared = Op() with { Types = With("App.Placed", Placed(m => [.. m, M("tier", "App.Tier")])) };

        var changes = CatalogDiff.Between([shared], [shared with { Types = new Dictionary<string, TypeShape>(shared.Types) { ["App.Tier"] = new EnumShape(["free", "pro", "team"]) } }]);

        Assert.Equal([("input.tier takes team.", false), ("result.tier may now be team", true)], changes.Select(c => (c.Message.Split(',')[0], c.Breaking)));
    }

    [Fact]
    public void An_operation_no_longer_internal_strands_no_one()
    {
        var change = Assert.Single(CatalogDiff.Between([Op() with { Internal = true }], [Op()]));

        Assert.False(change.Breaking);
    }

    [Fact]
    public void A_refusal_is_every_operations_so_its_change_is_told_once()
    {
        var removed = Assert.Single(CatalogDiff.Between([Op(), Op("orders.track")], [Op() with { Refusals = [] }, Op("orders.track") with { Refusals = [] }]));
        var added = Assert.Single(CatalogDiff.Between([Op()], [Op() with { Refusals = ["access.denied", "access.suspended"] }]));

        Assert.Equal((null, true), (removed.Operation, removed.Breaking));
        Assert.StartsWith("access.denied is no longer a refusal", removed.Message, StringComparison.Ordinal);
        Assert.Equal((null, false), (added.Operation, added.Breaking));
    }

    [Fact]
    public void A_read_that_now_writes_is_one_a_client_retries_without_a_key()
    {
        var change = Assert.Single(CatalogDiff.Between([Op() with { Effects = Effects.Read, Idempotency = Idempotency.Safe }], [Op() with { Effects = Effects.Write, Idempotency = Idempotency.Safe }]));

        Assert.True(change.Breaking);
    }

    [Fact]
    public void The_published_catalog_is_exactly_what_the_build_writes_or_its_out_of_date()
    {
        var published = CatalogFile.Serialize([Op()]);
        var renamed = Op() with
        {
            Type = "App.PlaceOrder",
            Types = new Dictionary<string, TypeShape>(Shapes.Where(s => s.Key != "App.Place").Append(new("App.PlaceOrder", Shapes["App.Place"])).OrderBy(s => s.Key, StringComparer.Ordinal), StringComparer.Ordinal),
        };

        Assert.Empty(CatalogDiff.Of(published, "catalog.json", [Op()]));
        Assert.Empty(CatalogDiff.Of(published.ReplaceLineEndings("\r\n"), "catalog.json", [Op()]));
        var stale = Assert.Single(CatalogDiff.Of(published, "catalog.json", [renamed]));
        Assert.Equal((null, false), (stale.Operation, stale.Breaking));
        Assert.StartsWith("catalog.json isn't what the build writes", stale.Message, StringComparison.Ordinal);
    }
}

internal static class Views
{
    public static Dictionary<string, TypeShape> And(this Dictionary<string, TypeShape> types, string name, TypeShape shape) =>
        new(types, StringComparer.Ordinal) { [name] = shape };
}
