namespace Levee.Cli.Tests;

/// <summary>
/// A number's unit said on a list's items or on a value object's type, compiled with Levee's generator and read as a build
/// is: published once where it's said, and held by <c>diff</c> at every number it counts, whatever said it.
/// </summary>
public sealed class UnitCatalogTests
{
    private static string Money(string unit = "[Unit(\"USD\")]", string wire = "decimal") => $$"""
        [System.Text.Json.Serialization.JsonConverter(typeof(MoneyJson))][ValueObject(typeof({{wire}}))]{{unit}} public readonly record struct Money({{wire}} Value);
        public sealed class MoneyJson : System.Text.Json.Serialization.JsonConverter<Money>
        {
            public override Money Read(ref System.Text.Json.Utf8JsonReader r, System.Type t, System.Text.Json.JsonSerializerOptions o) => throw new NotSupportedException();
            public override void Write(System.Text.Json.Utf8JsonWriter w, Money v, System.Text.Json.JsonSerializerOptions o) => throw new NotSupportedException();
        }
        """;

    private static string Contracts(string money, string amounts = "[property: Unit(\"USD\")] IReadOnlyList<decimal> Amounts", string paid = "Money Paid",
        string result = "Money", string events = "") => $$"""
        using Levee;
        namespace App;
        {{money}}
        [Operation("orders.total", "member", Platform = true, Effects = Effects.Write, Idempotency = Idempotency.Conflicts)]
        public sealed record TotalOrders({{amounts}}, {{paid}}) : IOperation<{{result}}>;
        {{events}}
        """;

    private const string Paid = "[ProductEvent(\"Order Paid\")] public sealed record OrderPaid(Money Paid);";

    private static IReadOnlyList<CatalogChange> Changes(string was, string now) => CatalogDiff.Between(Generated.Published(was), Generated.Published(now));

    [Fact]
    public void A_lists_unit_is_on_its_member_and_a_value_objects_on_its_type_said_once()
    {
        var catalog = Generated.Published(Contracts(Money(), paid: "[property: Unit(\"USD\")] Money Paid", events: Paid));

        var total = Assert.Single(catalog.Operations);
        Assert.Equal(new ValueShape(new("decimal", false), null, null, "USD"), total.Types["App.Money"]);
        // A member that agrees with its type says nothing more: the unit is published once, on the type.
        Assert.Equal([new("amounts", TypeRef.Parse("list<decimal>"), Unit: "USD"), new("paid", TypeRef.Parse("App.Money"))],
            ((RecordShape)total.Types["App.TotalOrders"]).Members);
        Assert.Equal(new ValueShape(new("decimal", false), null, null, "USD"), Assert.Single(catalog.Events).Types["App.Money"]);

        var text = CatalogFile.Serialize(catalog);
        Assert.Matches("\"wire\": \"decimal\",\\s+\"format\": null,\\s+\"pattern\": null,\\s+\"unit\": \"USD\"\\s+}", text);
        Assert.Equal(text, CatalogFile.Serialize(CatalogFile.Parse(text, CatalogFile.Name)));
        Assert.Empty(CatalogDiff.Of(text, CatalogFile.Name, catalog));
    }

    /// <summary>A catalog from before units on items and types: what it reads is what it said, and each unit said now strands no one.</summary>
    [Fact]
    public void A_catalog_from_before_reads_as_it_did_and_a_unit_said_now_is_new()
    {
        const string Before = """
            [
              {
                "name": "orders.total",
                "access": "member",
                "effects": "write",
                "idempotency": "conflicts",
                "platform": true,
                "scope": "platform",
                "internal": false,
                "streams": false,
                "handled": false,
                "summary": "",
                "type": "App.TotalOrders",
                "result": "App.Money",
                "replayable": true,
                "errors": [],
                "refusals": [],
                "types": {
                  "App.Money": {
                    "kind": "value",
                    "wire": "decimal",
                    "format": null,
                    "pattern": null
                  },
                  "App.TotalOrders": {
                    "kind": "record",
                    "members": [
                      {
                        "name": "amounts",
                        "type": "list<decimal>"
                      },
                      {
                        "name": "paid",
                        "type": "App.Money"
                      }
                    ]
                  }
                }
              }
            ]
            """;

        var published = CatalogFile.Parse(Before, CatalogFile.Name);
        Assert.Null(((ValueShape)Assert.Single(published.Operations).Types["App.Money"]).Unit);

        var changes = CatalogDiff.Of(Before, CatalogFile.Name, Generated.Published(Contracts(Money())));

        Assert.Equal(["input.amounts[] is counted in USD now.", "input.paid is counted in USD now.", "result is counted in USD now."],
            changes.Select(c => c.Message).Order(StringComparer.Ordinal));
        Assert.All(changes, c => Assert.False(c.Breaking));
    }

    /// <summary>A value object's unit changed or gone is the same number meaning something else everywhere it's carried: an input, a result, a declared event.</summary>
    [Fact]
    public void A_value_objects_unit_changed_strands_every_reader_of_where_its_carried()
    {
        var changed = Changes(Contracts(Money(), events: Paid), Contracts(Money("[Unit(\"EUR\")]"), events: Paid));
        var gone = Changes(Contracts(Money(), events: Paid), Contracts(Money(""), events: Paid));

        Assert.Equal([("orders.total", null, "input.paid is counted in EUR, was USD"), ("orders.total", null, "result is counted in EUR, was USD"), (null, "Order Paid", "properties.paid is counted in EUR, was USD")],
            changed.Select(c => (c.Operation, c.Event, c.Message[..c.Message.IndexOf(':', StringComparison.Ordinal)])));
        Assert.All(changed, c => Assert.True(c.Breaking));
        Assert.All(changed, c => Assert.EndsWith("Fix: keep it counted in USD, [Unit(\"USD\")] on App.Money; a value in another unit is a type of its own.", c.Message, StringComparison.Ordinal));
        Assert.Equal(3, gone.Count);
        Assert.All(gone, c => Assert.True(c.Breaking && c.Message.Contains("is no longer said to be counted in USD", StringComparison.Ordinal)));
    }

    [Fact]
    public void A_lists_items_unit_changed_or_gone_is_breaking_at_its_items()
    {
        var changed = Assert.Single(Changes(Contracts(Money("")), Contracts(Money(""), amounts: "[property: Unit(\"EUR\")] IReadOnlyList<decimal> Amounts")));
        var gone = Assert.Single(Changes(Contracts(Money("")), Contracts(Money(""), amounts: "IReadOnlyList<decimal> Amounts")));

        Assert.True(changed.Breaking);
        Assert.StartsWith("input.amounts[] is counted in EUR, was USD: a caller built on catalog.json reads it in USD", changed.Message, StringComparison.Ordinal);
        Assert.EndsWith("Fix: keep it counted in USD, [property: Unit(\"USD\")]; a value in another unit is a member of its own.", changed.Message, StringComparison.Ordinal);
        Assert.True(gone.Breaking);
        Assert.StartsWith("input.amounts[] is no longer said to be counted in USD", gone.Message, StringComparison.Ordinal);
    }

    /// <summary>Where a number's unit is said is no change to what it's counted in: only the committed catalog's text differs.</summary>
    [Fact]
    public void A_unit_moved_from_the_member_to_its_type_is_no_change()
    {
        var was = Contracts(Money(""), paid: "[property: Unit(\"USD\")] Money Paid", result: "int");
        var now = Contracts(Money(), result: "int");

        Assert.Empty(Changes(was, now));
        var moved = Assert.Single(CatalogDiff.Of(CatalogFile.Serialize(Generated.Published(was)), CatalogFile.Name, Generated.Published(now)));
        Assert.False(moved.Breaking);
        Assert.StartsWith("catalog.json isn't what the build writes", moved.Message, StringComparison.Ordinal);
    }

    /// <summary>A number wrapped in a value object of another unit, or unwrapped from one, keeps none of its readers' unit: the fix says what can carry it again.</summary>
    [Fact]
    public void A_number_wrapped_or_unwrapped_is_held_to_its_unit_once()
    {
        var wrapped = Assert.Single(Changes(Contracts(Money("[Unit(\"EUR\")]"), paid: "[property: Unit(\"USD\")] decimal Paid", result: "int"),
            Contracts(Money("[Unit(\"EUR\")]"), result: "int")));
        var unwrapped = Assert.Single(Changes(Contracts(Money()), Contracts(Money(), result: "decimal")));
        var widened = Changes(Contracts(Money(""), amounts: "[property: Unit(\"cent\")] int Amounts"), Contracts(Money(""), amounts: "[property: Unit(\"USD\")] long Amounts"));

        Assert.True(wrapped.Breaking);
        Assert.StartsWith("input.paid is counted in EUR, was USD", wrapped.Message, StringComparison.Ordinal);
        Assert.EndsWith("Fix: keep it counted in USD: a number with [property: Unit(\"USD\")], or a type counted in USD; a value in another unit is a member of its own.", wrapped.Message, StringComparison.Ordinal);
        Assert.True(unwrapped.Breaking);
        Assert.StartsWith("result is no longer said to be counted in USD", unwrapped.Message, StringComparison.Ordinal);
        Assert.EndsWith("Fix: keep carrying App.Money there, counted in USD; a value in another unit is a member of its own.", unwrapped.Message, StringComparison.Ordinal);
        Assert.Equal(["input.amounts is counted in USD, was cent", "input.amounts is long, was int"],
            widened.Select(c => c.Message[..c.Message.IndexOf(':', StringComparison.Ordinal)]).Order(StringComparer.Ordinal));
    }

    /// <summary>A unit moved off its type onto a member in another: the fix puts it back on the type, where the member's can't stay beside it.</summary>
    [Fact]
    public void A_types_unit_replaced_by_the_members_is_fixed_on_the_type_alone()
    {
        var change = Assert.Single(Changes(Contracts(Money(), result: "int"), Contracts(Money(""), paid: "[property: Unit(\"EUR\")] Money Paid", result: "int")));

        Assert.True(change.Breaking);
        Assert.EndsWith("Fix: keep it counted in USD, [Unit(\"USD\")] on App.Money, and the member's own [Unit] taken off; a value in another unit is a type of its own.",
            change.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_catalog_whose_member_and_type_disagree_on_a_unit_is_none_the_build_writes()
    {
        var text = CatalogFile.Serialize(Generated.Published(Contracts(Money("")))).Replace(
            "\"type\": \"App.Money\"", "\"type\": \"App.Money\",\n            \"unit\": \"EUR\"", StringComparison.Ordinal).Replace(
            "\"pattern\": null\n", "\"pattern\": null,\n        \"unit\": \"USD\"\n", StringComparison.Ordinal);

        var refused = Assert.ThrowsAny<Exception>(() => CatalogFile.Parse(text, CatalogFile.Name));

        Assert.Contains("orders.total: its type App.TotalOrders's member paid is counted in EUR, and its type App.Money in USD", refused.Message, StringComparison.Ordinal);
    }
}
