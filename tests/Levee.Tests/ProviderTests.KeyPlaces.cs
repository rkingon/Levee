using System.Net;
using Levee.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Levee.Tests;

/// <summary>A keyed action's key where the vendor reads it: a header, a query parameter, or a member of its body, held to the wire as the header is.</summary>
public sealed partial class ProviderTests
{
    private const string Charged = """{"id":"o-1","email":"ada@example.com","eta":null}""";

    [Fact]
    public async Task A_key_in_the_query_is_added_after_the_paths_own_escaped_on_every_attempt()
    {
        _transport.Then(HttpStatusCode.ServiceUnavailable).Then(HttpStatusCode.OK, Charged);
        var vendor = Vendor();

        var charged = await Charging(() => vendor.ChargeQueriedAsync("charges?mode=live", "sub-1:2026 11", Ct));

        Assert.True(charged.IsSuccess, charged.Error?.Message);
        Assert.Equal([$"https://vendor.test/v1/charges?mode=live&idempotency_key={KeyIn("acme", "sub-1:2026 11")}", $"https://vendor.test/v1/charges?mode=live&idempotency_key={KeyIn("acme", "sub-1:2026 11")}"],
            _transport.Sent.Select(s => s.Uri.AbsoluteUri));
        Assert.All(_transport.Sent, s => Assert.Null(s.Key));
    }

    [Fact]
    public async Task A_key_set_by_hand_in_the_query_the_paths_query_or_its_header_is_refused_before_anything_is_sent()
    {
        var vendor = Vendor();

        var queried = await Assert.ThrowsAsync<InvalidOperationException>(() => Charging(() => vendor.ChargeQueriedAsync("charges", "k-1", Ct, byHand: "mine")));
        var pathed = await Assert.ThrowsAsync<InvalidOperationException>(() => Charging(() => vendor.ChargeQueriedAsync("charges?idempotency_key=mine", "k-1", Ct)));
        var escaped = await Assert.ThrowsAsync<InvalidOperationException>(() => Charging(() => vendor.ChargeQueriedAsync("charges?mode=live&idempotency%5Fkey=mine#top", "k-1", Ct)));
        var headed = await Assert.ThrowsAsync<InvalidOperationException>(() => Charging(() => vendor.PayByHandAsync("k-1", Ct)));
        var credential = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Charging(() => vendor.ChargeQueriedAsync("charges", "k-1", Ct, credential: ProviderCredential.Query("conn-acme", "idempotency_key", "key-mark"))));

        Assert.Empty(_transport.Sent);
        Assert.All([queried, pathed, escaped], e => Assert.StartsWith(
            "vendor charge.queried sends its key in the query's idempotency_key, and was sent with idempotency_key set by WithQuery or written into its path's query", e.Message, StringComparison.Ordinal));
        Assert.StartsWith("vendor pay.by_hand sends its key in X-Pay-Key, and was sent with that header set by WithHeader", headed.Message, StringComparison.Ordinal);
        Assert.Contains("vendor charge.queried sends conn-acme's credential in the query's idempotency_key, where the action sends its idempotency key", credential.Message,
            StringComparison.Ordinal);
        Assert.DoesNotContain("key-mark", credential.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_key_in_the_body_is_the_bodys_own_sent_as_written_on_every_attempt()
    {
        _transport.Then(HttpStatusCode.OK, Charged).Then(HttpStatusCode.ServiceUnavailable).Then(HttpStatusCode.OK, Charged);
        var vendor = Vendor();

        var json = await Charging(() => vendor.ChargeMemberedAsync(new KeyedCharge("p-1", "sub-1:2026-11"), "sub-1:2026-11", Ct));
        var form = await Charging(() => vendor.ChargeFormedAsync(new KeyedCharge("p-1", "sub-1:2026-11"), "sub-1:2026-11", Ct));

        Assert.True(json.IsSuccess, json.Error?.Message);
        Assert.True(form.IsSuccess, form.Error?.Message);
        var key = KeyIn("acme", "sub-1:2026-11");
        Assert.Equal([$$"""{"part_number":"p-1","request_id":"{{key}}"}""", $"part_number=p-1&request_id={key}", $"part_number=p-1&request_id={key}"],
            _transport.Sent.Select(s => s.Body));
        Assert.All(_transport.Sent, s => Assert.Equal(("https://vendor.test/v1/charges", null), (s.Uri.AbsoluteUri, s.Key)));
    }

    [Fact]
    public async Task A_body_that_doesnt_carry_its_key_or_carries_another_is_refused_before_its_billed_record()
    {
        var ledger = new Ledger(_transport);
        var vendor = Vendor(more: s => s.AddSingleton<IBilledSendLedger>(ledger));

        var absent = await Assert.ThrowsAsync<InvalidOperationException>(() => Charging(() => vendor.ChargeMemberedAsync(new KeyedCharge("p-1", null), "k-1", Ct)));
        var another = await Assert.ThrowsAsync<InvalidOperationException>(() => Charging(() => vendor.ChargeMemberedAsync(new KeyedCharge("p-1", "k-2"), "k-1", Ct)));
        var formAbsent = await Assert.ThrowsAsync<InvalidOperationException>(() => Charging(() => vendor.ChargeFormedAsync(new KeyedCharge("p-1", null), "k-1", Ct)));
        var empty = await Assert.ThrowsAsync<InvalidOperationException>(() => Charging(() => vendor.ChargeUnbodiedAsync("k-1", Ct)));

        Assert.Empty(_transport.Sent);
        Assert.Empty(ledger.Started);
        Assert.All([absent, formAbsent], e => Assert.Contains("sends its key in its body's member request_id, and its body doesn't carry it", e.Message, StringComparison.Ordinal));
        Assert.StartsWith("vendor charge.membered sends its key in its body's member request_id, and its body carries another value there than the key it was sent with",
            another.Message, StringComparison.Ordinal);
        Assert.StartsWith("vendor charge.unbodied sends its key in its body's member request_id, and its body is empty", empty.Message, StringComparison.Ordinal);
        Assert.All([absent, another, formAbsent, empty], e => Assert.DoesNotContain("k-2", e.Message, StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_handler_that_changes_the_query_or_the_body_a_key_is_in_is_refused_at_the_wire()
    {
        var signed = Vendor(client: c => c.AddHttpMessageHandler(() => new Requery(query: "idempotency_key=other")));
        var rewritten = Vendor(client: c => c.AddHttpMessageHandler(() => new Requery(body: """{"part_number":"p-1","request_id":"other"}""")));

        var requeried = await Assert.ThrowsAsync<InvalidOperationException>(() => Charging(() => signed.ChargeQueriedAsync("charges", "k-1", Ct)));
        var rebodied = await Assert.ThrowsAsync<InvalidOperationException>(() => Charging(() => rewritten.ChargeMemberedAsync(new KeyedCharge("p-1", "k-1"), "k-1", Ct)));

        Assert.Empty(_transport.Sent);
        Assert.Contains("vendor charge.queried's idempotency key, in the query's idempotency_key, was changed by a handler", requeried.Message, StringComparison.Ordinal);
        Assert.Contains("vendor charge.membered's idempotency key, in the body's request_id, was changed by a handler", rebodied.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_handler_that_signs_the_query_beside_its_key_is_sent()
    {
        _transport.Then(HttpStatusCode.OK, Charged);
        var signed = Vendor(client: c => c.AddHttpMessageHandler(() => new Requery(query: "sig=abc")));

        var charged = await Charging(() => signed.ChargeQueriedAsync("charges", "k-1", Ct));

        Assert.True(charged.IsSuccess, charged.Error?.Message);
        Assert.Equal($"https://vendor.test/v1/charges?idempotency_key={KeyIn("acme", "k-1")}&sig=abc", Assert.Single(_transport.Sent).Uri.AbsoluteUri);
    }

    [Fact]
    public void A_key_in_two_places_a_blank_one_one_on_an_unkeyed_action_or_in_a_header_the_trace_is_written_into_stops_registration()
    {
        var twice = Assert.Throws<InvalidOperationException>(() => new ServiceCollection().AddLeveeProvider<KeyedTwice>(_ => { }));
        var blank = Assert.Throws<InvalidOperationException>(() => new ServiceCollection().AddLeveeProvider<KeyedBlank>(_ => { }));
        var unkeyed = Assert.Throws<InvalidOperationException>(() => new ServiceCollection().AddLeveeProvider<QueriedRead>(_ => { }));
        var traced = Assert.Throws<InvalidOperationException>(() => new ServiceCollection().AddLeveeProvider<KeyedTraced>(_ => { }));

        Assert.StartsWith("KeyedTwice.ChargeAsync names its key in more than one place, KeyHeader and KeyMember", twice.Message, StringComparison.Ordinal);
        Assert.Equal("KeyedBlank.ChargeAsync's [ProviderAction] names an empty KeyQuery.", blank.Message);
        Assert.StartsWith("QueriedRead.ReadAsync acts Reads and names where a key goes, KeyMember = \"request_id\"", unkeyed.Message, StringComparison.Ordinal);
        Assert.Contains("Fix: declare it Acts.ByKey and send its key, or take KeyMember off.", unkeyed.Message, StringComparison.Ordinal);
        Assert.StartsWith("KeyedTraced.ChargeAsync sends its key in traceparent, a header .NET writes the current trace into", traced.Message, StringComparison.Ordinal);
    }
}
