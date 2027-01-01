using View = Levee.Cli.CatalogCommand.OperationView;

namespace Levee.Cli.Tests;

/// <summary>
/// Each change the contract diff tells apart, published against built and built against published: whether some reader (a
/// platform taking a caller's input or a job's, a client reading an answer, the platform reading one it kept) can't read
/// what some writer wrote. <see cref="WireTests"/> proves the wire does what each rests on.
/// </summary>
public sealed class CatalogDiffTests
{
    private static TypeRef T(string type) => TypeRef.Parse(type);

    private static ScalarRef S(string scalar) => new(scalar, false);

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
        ["App.Paid"] = new ChoiceShape([new(new("card", null), new NamedRef("App.Card", false))]),
        ["App.Pay"] = new ChoiceShape([new(new("card", null), new NamedRef("App.Card", false))]),
        ["App.Card"] = R(M("last4", "string")),
        ["App.Zip"] = new ValueShape(S("string"), null, "^[0-9]{5}$"),
    };

    private static View Op(string name = "orders.place", string type = "App.Place") =>
        new(name, "member", Effects.Write, Idempotency.Conflicts, Platform: false, OperationScope.Input, Internal: false, Streams: false, Handled: true, "Places an order.", type, T("App.Placed"), Replayable: true,
            ["orders.closed"], ["access.denied"], Shapes);

    private static Dictionary<string, TypeShape> With(string type, TypeShape shape) => new(Shapes, StringComparer.Ordinal) { [type] = shape };

    /// <summary>Two catalogs of operations alone, as an app with no product events publishes.</summary>
    private static IReadOnlyList<CatalogChange> Between(View[] published, View[] built) => CatalogDiff.Between(new(published), new(built));

    private static RecordShape Place(Func<List<MemberShape>, IEnumerable<MemberShape>> change) => new([.. change([.. ((RecordShape)Shapes["App.Place"]).Members])]);

    private static RecordShape Placed(Func<List<MemberShape>, IEnumerable<MemberShape>> change) => new([.. change([.. ((RecordShape)Shapes["App.Placed"]).Members])]);

    private static IEnumerable<MemberShape> Replace(List<MemberShape> members, string name, MemberShape with) => members.Select(m => m.Name == name ? with : m);

    /// <summary>Each case: the operation the build serves, against <see cref="Op"/> published.</summary>
    private static readonly Dictionary<string, Func<View, View>> Built = new()
    {
        ["an input member, new and required"] = o => o with { Types = With("App.Place", Place(m => [.. m, M("priority", "int")])) },
        ["an input member, new with a default"] = o => o with { Types = With("App.Place", Place(m => [.. m, M("priority", "int", @default: "1")])) },
        ["an input member, new and nullable"] = o => o with { Types = With("App.Place", Place(m => [.. m, M("tag", "string?", @default: "null")])) },
        ["an input member, gone"] = o => o with { Types = With("App.Place", Place(m => m.Where(x => x.Name != "note"))) },
        ["an input member, now required"] = o => o with { Types = With("App.Place", Place(m => Replace(m, "note", M("note", "string?")))) },
        ["an input member, now with a default"] = o => o with { Types = With("App.Place", Place(m => Replace(m, "size", M("size", "int", @default: "1")))) },
        ["an input member, no longer taking null"] = o => o with { Types = With("App.Place", Place(m => Replace(m, "note", M("note", "string", @default: "null")))) },
        ["an input member, with another default"] = o => o with { Types = With("App.Place", Place(m => Replace(m, "note", M("note", "string?", @default: "\"none\"")))) },
        ["an input member, now taking null"] =o => o with { Types = With("App.Place", Place(m => Replace(m, "tenant", M("tenant", "string?")))) },
        ["an input member, of another type"] = o => o with { Types = With("App.Place", Place(m => Replace(m, "size", M("size", "long")))) },
        ["an input member, renamed only in case"] = o => o with { Types = With("App.Place", Place(m => Replace(m, "tenant", M("Tenant", "string")))) },
        ["an input enum value, renamed only in case"] = o => o with { Types = With("App.Tier", new EnumShape(["free", "Pro"])) },
        ["an input member's own member, gone"] = o => o with { Types = With("App.Line", R()) },
        ["an input enum, without a value"] = o => o with { Types = With("App.Tier", new EnumShape(["free"])) },
        ["an input enum, with a value"] = o => o with { Types = With("App.Tier", new EnumShape(["free", "pro", "team"])) },
        ["an input choice, without a case"] = o => o with { Types = With("App.Place", Place(m => Replace(m, "pay", M("pay", "App.Pay2")))).And("App.Pay2", new ChoiceShape([])) },
        ["a value object, held to another pattern"] = o => o with { Types = With("App.Zip", new ValueShape(S("string"), null, "^[0-9]{9}$")) },
        ["a value object, as the scalar it writes"] = o => o with { Types = With("App.Place", Place(m => Replace(m, "tenant", M("tenant", "App.Tenant")))).And("App.Tenant", new ValueShape(S("string"), null, null)) },
        ["a record that holds itself, unchanged"] = o => o with { Types = With("App.Folder", R(M("name", "string"), M("parent", "App.Folder?", @default: "null"))) },
        ["a result member, new without a default"] = o => o with { Types = With("App.Placed", Placed(m => [.. m, M("eta", "DateOnly")])) },
        ["a result member with a default, gone and its name retired"] = o => o with { Types = With("App.Placed", new RecordShape([.. Placed(m => m.Where(x => x.Name != "total")).Members], ["total"])) },
        ["a result record, retiring a name it never had"] = o => o with { Types = With("App.Placed", new RecordShape(((RecordShape)Shapes["App.Placed"]).Members, ["score"])) },
        ["an input member, gone and its name retired"] = o => o with { Types = With("App.Place", new RecordShape([.. Place(m => m.Where(x => x.Name != "note")).Members], ["note"])) },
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
        ["a result choice, with a case"] = o => o with { Types = With("App.Paid", new ChoiceShape([new(new("card", null), new NamedRef("App.Card", false)), new(new(null, 2), new NamedRef("App.Line", false))])) },
        ["a result choice, without a case"] = o => o with { Types = With("App.Paid", new ChoiceShape([])) },
        ["an input choice, with a case"] = o => o with { Types = With("App.Pay", new ChoiceShape([new(new("card", null), new NamedRef("App.Card", false)), new(new("cash", null), new NamedRef("App.Line", false))])) },
        ["its access"] = o => o with { Access = "admin" },
        ["its scope"] = o => o with { Scope = OperationScope.Caller },
        ["now reaching every holder"] = o => o with { Holders = Holders.Any },
        ["now consenting for a holder"] = o => o with { Holders = Holders.Consent },
        ["now at its caller's parent's level"] = o => o with { Scope = OperationScope.Parent },
        ["its streaming"] = o => o with { Streams = true },
        ["internal"] = o => o with { Internal = true },
        ["now writing the world outside"] = o => o with { Effects = Effects.Write | Effects.External },
        ["no longer safe to repeat"] = o => o with { Idempotency = Idempotency.None },
        ["safer to repeat"] = o => o with { Idempotency = Idempotency.Idempotent },
        ["now held to the version its caller saw"] = o => o with { Versioned = true },
        ["now joining its caller to its partition"] = o => o with { Joins = Join.Found },
        ["its summary"] = o => o with { Summary = "Places one order." },
        ["an input member, now described"] = o => o with { Types = With("App.Place", Place(m => Replace(m, "tenant", M("tenant", "string") with { Description = "Who it's for." }))) },
        ["an error, no longer declared"] = o => o with { Errors = [] },
        ["an error, newly declared"] = o => o with { Errors = ["orders.closed", "orders.empty"] },
    };

    /// <summary>
    /// Each case built against <see cref="Op"/> published, and the reverse, <see cref="Op"/> built against the case published:
    /// whether each is breaking, and how the first begins.
    /// </summary>
    public static TheoryData<string, bool, bool, string> Cases() => new()
    {
        { "an input member, new and required", true, true, "input.priority is new and required: a caller built on catalog.json is without it, and it's required; a job queued under catalog.json is without it" },
        { "an input member, new with a default", true, true, "input.priority is new, with a default: a write a process's step sent before the deploy is sent again by its rerun with priority at 1, which its key didn't hold, so a step in flight runs it again. Fix: add it nullable" },
        { "an input member, new and nullable", false, true, "input.tag is new, with a default." },
        { "an input member, gone", true, false, "input.note is gone: a caller built on catalog.json carries it, and a member the platform doesn't know is refused; a job queued under catalog.json carries it" },
        { "an input member, now required", true, false, "input.note no longer has a default: a caller built on catalog.json may leave it out, as its default allowed, and that's refused now; a job queued under catalog.json may be without it, written before it was added" },
        { "an input member, now with a default", false, true, "input.size now has a default, 1." },
        { "an input member, no longer taking null", true, false, "input.note no longer takes null: a caller built on catalog.json may hold null there, which is refused now; a job queued under catalog.json may hold null there" },
        { "an input member, now taking null", false, true, "input.tenant now takes null." },
        { "an input member, with another default", true, true, "input.note defaults to \"none\", was null: a caller built on catalog.json that leaves it out is read as \"none\", where it meant null; a job queued under catalog.json, written without it, is read as \"none\", where it meant null; a write a process's step sent before the deploy, leaving input.note out, is sent again by its rerun at \"none\", where its key held null, so a step in flight runs it again" },
        { "an input member, of another type", true, true, "input.size is long, was int: a caller built on catalog.json carries the old one" },
        { "an input member's own member, gone", true, true, "input.lines[].sku is gone:" },
        { "an input enum, without a value", true, false, "input.tier no longer has pro: a caller built on catalog.json may hold pro, which is refused now" },
        { "an input enum, with a value", false, true, "input.tier has team now." },
        { "an input choice, without a case", true, false, "input.pay no longer has its card case: a caller built on catalog.json may hold its card case, which is refused now" },
        { "an input choice, with a case", false, true, "input.pay has its cash case now." },
        { "a value object, held to another pattern", true, true, "input.zip's pattern is '^[0-9]{9}$', was '^[0-9]{5}$': a caller built on catalog.json carries values its converter may refuse" },
        { "a result member, new without a default", true, true, "result.eta is new and required: an answer kept under its key before (a retry's replay) is without it, and it's required" },
        { "a result member, new with a default", false, true, "result.eta is new, with a default." },
        { "a result member without a default, gone", true, true, "result.id is gone: a client built on catalog.json requires it, and it isn't answered; an answer kept under its key before (a retry's replay) holds it as Guid, and its name, not retired, may come back as another shape" },
        { "a result record, retiring a name it never had", false, true, "result retires score." },
        { "a result member with a default, gone", true, false, "result.total is gone: a client built on catalog.json reads it as int, and its name, not retired, may come back as another shape" },
        { "a result member, with another default", true, true, "result.total defaults to 5, was 0: an answer kept under its key before (a retry's replay), written without it, is read as 5, where it meant 0" },
        { "a result member, without its default now", true, false, "result.total no longer has a default: an answer kept under its key before (a retry's replay) may be without it, written before it was added, and that's refused now" },
        { "a result member, now maybe null", true, true, "result.id now takes null: a client built on catalog.json refuses the null it may be answered now." },
        { "a result member, never null now", true, true, "result.note no longer takes null: an answer kept under its key before (a retry's replay) may hold null there, which is refused now" },
        { "the result, now maybe null", true, true, "result now takes null: a client built on catalog.json refuses the null it may be answered now." },
        { "a result enum, with a value", true, true, "result.level has team now: a client built on catalog.json can't read team, which it may be answered now." },
        { "a result enum, without a value", true, true, "result.level no longer has pro: an answer kept under its key before (a retry's replay) may hold pro, which is refused now" },
        { "a result choice, with a case", true, true, "result.card has its 2 case now: a client built on catalog.json can't read its 2 case" },
        { "a result choice, without a case", true, true, "result.card no longer has its card case: an answer kept under its key before" },
        { "its access", true, true, "access is 'admin', was 'member'" },
        { "its scope", true, true, "scoped by caller, was input" },
        { "now at its caller's parent's level", true, true, "scoped by parent, was input" },
        { "now reaching every holder", true, true, "now reaches every holder's rows in its scope (Holders = Holders.Any), and reached its caller's holder's" },
        { "now consenting for a holder", true, true, "now consents for the holder its input names (Holders = Holders.Consent), refused to a caller that holds one, and reached its caller's holder's" },
        { "its streaming", true, true, "now a subscription, and was answered once" },
        { "internal", true, false, "now internal, so no client can call it" },
        { "now writing the world outside", true, false, "declares write|external (conflicts), was write (conflicts): a repeat is less safe" },
        { "no longer safe to repeat", true, false, "declares write (none), was write (conflicts): a repeat is less safe" },
        { "safer to repeat", false, true, "declares write (idempotent), was write (conflicts): a repeat is at least as safe" },
        { "now held to the version its caller saw", false, true, "now held to the version its caller saw (IVersionedOperation): a stale edit is refused store.stale" },
        { "now joining its caller to its partition", true, true, "joins its caller to its partition as found, was none: who may run it" },
        { "its summary", false, false, "its summary changed." },
        { "an input member, now described", false, false, "input.tenant's description is new." },
        { "an error, no longer declared", true, false, "no longer declares orders.closed" },
        { "an error, newly declared", false, true, "declares orders.empty" },
    };

    [Fact]
    public void A_member_marked_or_unmarked_is_said_and_breaks_no_one()
    {
        var op = Op();
        var (label, record) = op.Types.Where(t => t.Key == op.Type).Select(t => (t.Key, (RecordShape)t.Value)).Single();
        CatalogCommand.OperationView With(Func<MemberShape, MemberShape> mark) =>
            op with { Types = op.Types.ToDictionary(t => t.Key, t => t.Key == label ? record with { Members = [mark(record.Members[0]), .. record.Members.Skip(1)] } : t.Value, StringComparer.Ordinal) };
        var at = $"input.{record.Members[0].Name}";

        var marked = Between([op], [With(m => m with { Secret = true, Personal = true })]);
        var unmarked = Assert.Single(Between([With(m => m with { Secret = true })], [op]));

        Assert.Equal([(false, $"{at} is now marked secret."), (false, $"{at} is now marked personal.")], marked.Select(c => (c.Breaking, c.Message)));
        Assert.Equal((false, $"{at} is no longer marked secret."), (unmarked.Breaking, unmarked.Message));
        Assert.DoesNotContain("secret", CatalogFile.Serialize(new([op])), StringComparison.Ordinal);
    }

    /// <summary>
    /// An app's word beginning levee., which LEVEE261 refuses since 0.18, renamed: the fix grants the new word as the old was,
    /// never keeping the old, which no build accepts. A module's own operation keeps the usual fix.
    /// </summary>
    [Fact]
    public void An_apps_word_LEVEE261_refuses_renamed_is_fixed_by_granting_the_new_one_never_by_keeping_it()
    {
        var renamed = Assert.Single(Between([Op() with { Access = "levee.tagger" }], [Op() with { Access = "tagger" }]));
        var modules = Assert.Single(Between([Op() with { Access = "levee.directory.read", Module = "organizations" }], [Op() with { Access = "levee.directory.write", Module = "organizations" }]));

        Assert.True(renamed.Breaking);
        Assert.Contains("Fix: keep the app's own 'tagger', granted in the access policy wherever 'levee.tagger' was", renamed.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("keep 'levee.tagger'", renamed.Message, StringComparison.Ordinal);
        Assert.Contains("Fix: keep 'levee.directory.read' while its callers keep their access", modules.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_member_added_with_a_default_to_what_no_process_sends_as_a_write_is_compatible()
    {
        var read = Op() with { Effects = Effects.Read, Idempotency = Idempotency.Safe };

        var found = Assert.Single(Between([read], [Built["an input member, new with a default"](read)]));

        Assert.False(found.Breaking, found.Message);
    }

    /// <summary>
    /// An operation moved to its caller's parent's level reads another level's rows: a catalog published before the level
    /// existed (alpha.6.5's, every scope one of four) is read as its input's, and the build's is breaking against it.
    /// </summary>
    [Fact]
    public void An_operation_moved_to_its_callers_parents_level_breaks_against_a_catalog_from_before_the_level()
    {
        var read = Op("routes.find") with { Effects = Effects.Read, Idempotency = Idempotency.Safe, Errors = [], Replayable = false };
        var published = CatalogFile.Serialize(new([read]));
        Assert.Contains("\"scope\": \"input\"", published, StringComparison.Ordinal);

        var moved = Assert.Single(CatalogDiff.Of(published, "catalog.json", new([read with { Scope = OperationScope.Parent }])));

        Assert.True(moved.Breaking, moved.Message);
        Assert.StartsWith("scoped by parent, was input", moved.Message, StringComparison.Ordinal);
        Assert.Contains("\"scope\": \"parent\"", CatalogFile.Serialize(new([read with { Scope = OperationScope.Parent }])), StringComparison.Ordinal);
    }

    [Fact]
    public void Reaching_every_holder_is_written_only_where_declared_and_a_catalog_without_it_reaches_its_own()
    {
        var published = CatalogFile.Serialize(new([Op()]));
        Assert.DoesNotContain("\"holders\"", published, StringComparison.Ordinal);

        Assert.Empty(CatalogDiff.Of(published, "catalog.json", new([Op() with { Holders = Holders.Own }])));
        Assert.Contains("\"holders\": \"any\"", CatalogFile.Serialize(new([Op() with { Holders = Holders.Any }])), StringComparison.Ordinal);
        var consenting = CatalogFile.Serialize(new([Op() with { Holders = Holders.Consent }]));
        Assert.Contains("\"holders\": \"consent\"", consenting, StringComparison.Ordinal);
        var dropped = Assert.Single(CatalogDiff.Of(consenting, "catalog.json", new([Op()])));
        Assert.True(dropped.Breaking);
        Assert.StartsWith("no longer consents for the holder its input names (Holders = Holders.Consent)", dropped.Message, StringComparison.Ordinal);
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void A_change_strands_a_reader_of_what_a_writer_wrote_or_doesnt_each_way(string change, bool forward, bool backward, string message)
    {
        var found = Assert.Single(Between([Op()], [Built[change](Op())]));
        var reversed = Assert.Single(Between([Built[change](Op())], [Op()]));

        Assert.Equal(("orders.place", forward, "orders.place", backward), (found.Operation, found.Breaking, reversed.Operation, reversed.Breaking));
        Assert.StartsWith(message, found.Message, StringComparison.Ordinal);
        Assert.Equal(forward, found.Message.Contains("Fix: ", StringComparison.Ordinal));
        Assert.Equal(backward, reversed.Message.Contains("Fix: ", StringComparison.Ordinal));
    }

    /// <summary>
    /// A name retired keeps the member's removal from stranding anyone it otherwise wouldn't, and taken again is two changes:
    /// the retirement dropped, which strands what was kept, and the member new.
    /// </summary>
    [Fact]
    public void A_removal_with_its_name_retired_strands_only_whom_the_removal_itself_does()
    {
        Assert.Equal(new CatalogChange("orders.place", false, "result.total is gone, its name retired."),
            Assert.Single(Between([Op()], [Built["a result member with a default, gone and its name retired"](Op())])));
        var input = Assert.Single(Between([Op()], [Built["an input member, gone and its name retired"](Op())]));
        Assert.True(input.Breaking);
        Assert.StartsWith("input.note is gone, its name retired: a caller built on catalog.json carries it, and a member the platform doesn't know is refused", input.Message, StringComparison.Ordinal);
        Assert.EndsWith("Fix: keep it, unused if need be, until nothing written or read with it is left.", input.Message, StringComparison.Ordinal);

        var back = Between([Built["a result member with a default, gone and its name retired"](Op())], [Op()]);
        Assert.Equal([("result.total is new, with a default.", false), ("result no longer retires total, so another member may take it", true)], back.Select(c => (c.Message.Split(':')[0], c.Breaking)));
    }

    /// <summary>An internal operation that keeps no answer has no reader across the deploy to hold a retired name for.</summary>
    [Fact]
    public void A_retirement_dropped_strands_no_one_where_nothing_reads_across_the_deploy()
    {
        var inside = Op() with { Internal = true, Idempotency = Idempotency.None, Replayable = false };

        Assert.False(Assert.Single(Between([Built["a result record, retiring a name it never had"](inside)], [inside])).Breaking);
        Assert.False(Assert.Single(Between([inside], [Built["a result member with a default, gone"](inside)])).Breaking);
    }

    [Theory]
    [InlineData("an input member, renamed only in case")]
    [InlineData("an input enum value, renamed only in case")]
    [InlineData("a value object, as the scalar it writes")]
    [InlineData("a record that holds itself, unchanged")]
    public void What_the_wire_reads_the_same_is_no_change(string change)
    {
        Assert.Empty(Between([Op()], [Built[change](Op())]));
        Assert.Empty(Between([Built[change](Op())], [Op()]));
    }

    /// <summary>A stream's item isn't kept, and nothing is queued to open one: its client is the one reader across the deploy.</summary>
    [Theory]
    [InlineData("a result member, new without a default", false)]
    [InlineData("a result member, never null now", false)]
    [InlineData("a result enum, without a value", false)]
    [InlineData("a result member, now maybe null", true)]
    [InlineData("an input member, with another default", true)]
    public void A_subscription_is_read_across_the_deploy_by_its_client_alone(string change, bool breaking)
    {
        var watch = Op() with { Streams = true, Effects = Effects.Read, Idempotency = Idempotency.Safe };

        Assert.Equal(breaking, Assert.Single(Between([watch], [Built[change](watch)])).Breaking);
    }

    /// <summary>
    /// What the platform kept is read again only where it keeps one: a key keeps a write's answer that carries no secret, and
    /// a process's step records an answer of what a process may send (not <c>Idempotency.None</c>). An internal operation
    /// answers no client, so with neither kept, a result read across the deploy has no reader.
    /// </summary>
    [Theory]
    [InlineData(true, Idempotency.Conflicts, true, "an answer kept under its key before (a retry's replay) is without it, and it's required; an answer a process's step recorded before is without it")]
    [InlineData(false, Idempotency.Conflicts, true, "an answer a process's step recorded before is without it")]
    [InlineData(true, Idempotency.None, true, "an answer kept under its key before (a retry's replay) is without it, and it's required.")]
    [InlineData(false, Idempotency.None, false, "result.eta is new and required.")]
    public void An_answer_is_read_again_only_where_the_platform_keeps_one(bool replayable, Idempotency idempotency, bool breaking, string message)
    {
        var inside = Op() with { Internal = true, Replayable = replayable, Idempotency = idempotency };

        var change = Assert.Single(Between([inside], [Built["a result member, new without a default"](inside)]));

        Assert.Equal(breaking, change.Breaking);
        Assert.Contains(message, change.Message, StringComparison.Ordinal);
    }

    /// <summary>A unit is held as its member's type is: gone from an answer nobody reads again, it strands no one.</summary>
    [Fact]
    public void A_unit_gone_from_an_answer_with_no_reader_strands_no_one()
    {
        var counted = Op() with { Internal = true, Replayable = false, Idempotency = Idempotency.None,
            Types = With("App.Placed", Placed(m => Replace(m, "total", M("total", "int", @default: "0") with { Unit = "USD" }))) };

        var change = Assert.Single(Between([counted], [counted with { Types = Shapes }]));

        Assert.Equal(("result.total is no longer said to be counted in USD.", false), (change.Message, change.Breaking));
    }

    [Fact]
    public void A_read_keeps_nothing_under_a_key_but_a_process_records_its_answer()
    {
        var read = Op() with { Internal = true, Effects = Effects.Read, Idempotency = Idempotency.Safe };

        var change = Assert.Single(Between([read], [Built["a result member, new without a default"](read)]));

        Assert.StartsWith("result.eta is new and required: an answer a process's step recorded before is without it, and it's required. Fix: ",
            change.Message, StringComparison.Ordinal);
    }

    /// <summary>No client calls an internal operation, so what's read across the deploy is a job's input and an answer kept.</summary>
    [Theory]
    [InlineData("an input member, with another default", true)]
    [InlineData("an input member, now required", true)]
    [InlineData("a result member, now maybe null", false)]
    [InlineData("a result enum, with a value", false)]
    [InlineData("an input member, gone", true)]
    [InlineData("a result member, new without a default", true)]
    [InlineData("a result member, never null now", true)]
    public void An_internal_operation_is_read_across_the_deploy_by_its_jobs_and_what_it_kept(string change, bool breaking)
    {
        var inside = Op() with { Internal = true };

        Assert.Equal(breaking, Assert.Single(Between([inside], [Built[change](inside)])).Breaking);
    }

    [Fact]
    public void An_operation_removed_or_renamed_strands_whoever_calls_it_by_name_and_one_added_strands_no_one()
    {
        var changes = Between([Op(), Op("orders.cancel", type: "App.Cancel")], [Op(), Op("orders.cancel_one", type: "App.Cancel"), Op("orders.track", type: "App.Track")]);

        Assert.Equal([("orders.cancel", true), ("orders.track", false)], changes.Select(c => (c.Operation!, c.Breaking)));
        Assert.StartsWith("renamed orders.cancel_one.", changes[0].Message, StringComparison.Ordinal);
        Assert.StartsWith("removed.", Assert.Single(Between([Op(), Op("orders.track", type: "App.Track")], [Op()])).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_record_both_sides_carry_with_a_new_required_member_strands_who_sends_it_and_what_was_kept()
    {
        var shared = Op() with { Types = With("App.Placed", Placed(m => [.. m, M("line", "App.Line")])) };

        var changes = Between([shared], [shared with { Types = new Dictionary<string, TypeShape>(shared.Types) { ["App.Line"] = R(M("sku", "int"), M("qty", "int")) } }]);

        Assert.Equal([("input.lines[].qty is new and required", true), ("result.line.qty is new and required", true)],
            changes.Select(c => (c.Message.Split(':')[0], c.Breaking)));
    }

    [Fact]
    public void A_type_both_sides_carry_is_judged_from_each()
    {
        var shared = Op() with { Types = With("App.Placed", Placed(m => [.. m, M("tier", "App.Tier")])) };

        var changes = Between([shared], [shared with { Types = new Dictionary<string, TypeShape>(shared.Types) { ["App.Tier"] = new EnumShape(["free", "pro", "team"]) } }]);

        Assert.Equal([("input.tier has team now.", false), ("result.tier has team now", true)], changes.Select(c => (c.Message.Split(':')[0], c.Breaking)));
    }

    [Fact]
    public void An_operation_no_longer_internal_strands_no_one()
    {
        var change = Assert.Single(Between([Op() with { Internal = true }], [Op()]));

        Assert.False(change.Breaking);
    }

    [Fact]
    public void A_refusal_is_every_operations_so_its_change_is_told_once()
    {
        var removed = Assert.Single(Between([Op(), Op("orders.track")], [Op() with { Refusals = [] }, Op("orders.track") with { Refusals = [] }]));
        var added = Assert.Single(Between([Op()], [Op() with { Refusals = ["access.denied", "access.suspended"] }]));

        Assert.Equal((null, true), (removed.Operation, removed.Breaking));
        Assert.StartsWith("access.denied is no longer a refusal", removed.Message, StringComparison.Ordinal);
        Assert.Equal((null, false), (added.Operation, added.Breaking));
    }

    [Fact]
    public void A_read_that_now_writes_is_one_a_client_retries_without_a_key()
    {
        var change = Assert.Single(Between([Op() with { Effects = Effects.Read, Idempotency = Idempotency.Safe }], [Op() with { Effects = Effects.Write, Idempotency = Idempotency.Safe }]));

        Assert.True(change.Breaking);
    }

    [Fact]
    public void The_published_catalog_is_exactly_what_the_build_writes_or_its_out_of_date()
    {
        var published = CatalogFile.Serialize(new([Op()]));
        var renamed = Op() with
        {
            Type = "App.PlaceOrder",
            Types = new Dictionary<string, TypeShape>(Shapes.Where(s => s.Key != "App.Place").Append(new("App.PlaceOrder", Shapes["App.Place"])).OrderBy(s => s.Key, StringComparer.Ordinal), StringComparer.Ordinal),
        };

        Assert.Empty(CatalogDiff.Of(published, "catalog.json", new([Op()])));
        Assert.Empty(CatalogDiff.Of(published.ReplaceLineEndings("\r\n"), "catalog.json", new([Op()])));
        var stale = Assert.Single(CatalogDiff.Of(published, "catalog.json", new([renamed])));
        Assert.Equal((null, false), (stale.Operation, stale.Breaking));
        Assert.StartsWith("catalog.json isn't what the build writes", stale.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void The_scaffolds_catalog_was_never_published_so_the_first_written_over_it_strands_no_one()
    {
        var scaffold = NewApp.Templates("Acme.Billing", global::Levee.Cli.Cli.Version, packageSource: null)["src/Acme.Billing.Host/catalog.json"];
        var placeholder = CatalogFile.Parse(scaffold, "catalog.json");
        // Its placeholder refusal and its ping gone, which against a published catalog is breaking twice over.
        Assert.Contains(CatalogDiff.Between(placeholder, new([Op()])), c => c.Breaking);

        Assert.Empty(CatalogDiff.Of(scaffold, "catalog.json", placeholder));
        var first = Assert.Single(CatalogDiff.Of(scaffold, "catalog.json", new([Op()])));
        Assert.Equal((null, false), (first.Operation, first.Breaking));
        Assert.StartsWith("catalog.json is the one dotnet levee new wrote", first.Message, StringComparison.Ordinal);

        // Written, it's published, and so is one only like the scaffold's: what strands a client is breaking again.
        var written = CatalogFile.Serialize(new([Op()]));
        Assert.Contains(CatalogDiff.Of(written, "catalog.json", new([Op() with { Refusals = [] }])), c => c.Breaking);
        Assert.Contains(CatalogDiff.Of(CatalogFile.Serialize(new([.. placeholder.Operations.Select(o => o with { Summary = "Pings." })])), "catalog.json", new([Op()])), c => c.Breaking);
    }
}

internal static class Views
{
    public static Dictionary<string, TypeShape> And(this Dictionary<string, TypeShape> types, string name, TypeShape shape) =>
        new(types, StringComparer.Ordinal) { [name] = shape };
}
