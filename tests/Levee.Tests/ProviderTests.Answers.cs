using System.Net;
using Levee.Http;
using Microsoft.Extensions.Logging;

namespace Levee.Tests;

public sealed partial class ProviderTests
{
    [Theory]
    [InlineData("""{"price":1.5}""", "a required member missing")]
    [InlineData("""{"part_number":null,"price":1.5}""", "null where the record has none")]
    [InlineData("""{"part_number":"p","price":"1.5"}""", "a number as a string")]
    [InlineData("""{"part_number":"p","part_number":"q","price":1.5}""", "a member twice")]
    [InlineData("<html>maintenance</html>", "what isn't JSON")]
    [InlineData("null", "null")]
    public async Task An_answer_that_isnt_its_record_is_unexpected_and_repeating_it_cant_help(string body, string _)
    {
        _transport.Then(HttpStatusCode.OK, body);

        var quote = await Vendor().LookupAsync("p", Ct);

        Assert.Equal((ErrorKind.Conflict, LeveeErrors.ProviderUnexpectedResponse, false), (quote.Error!.Kind, quote.Error.Code, quote.Error.Transient));
        Assert.Single(_transport.Sent);
    }

    [Fact]
    public async Task A_status_the_action_doesnt_read_is_unexpected()
    {
        _transport.Then(HttpStatusCode.Unauthorized, """{"message":"bad key"}""");

        var quote = await Vendor().LookupAsync("p", Ct);

        Assert.Equal(LeveeErrors.ProviderUnexpectedResponse, quote.Error!.Code);
        Assert.Contains("401", quote.Error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("bad key", quote.Error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_action_reads_its_own_statuses_into_the_vendors_records()
    {
        _transport.Then(HttpStatusCode.NotFound).Then(HttpStatusCode.UnprocessableEntity, """{"message":"discontinued"}""").Then(HttpStatusCode.Conflict);
        var vendor = Vendor();

        var none = await vendor.FindAsync("p", Ct);
        var refused = await vendor.FindAsync("p", Ct);
        var other = await vendor.FindAsync("p", Ct);

        Assert.Null(none.Value);
        Assert.Equal(("part.refused", "discontinued"), (refused.Error!.Code, refused.Error.Message));
        Assert.Equal(LeveeErrors.ProviderUnexpectedResponse, other.Error!.Code);
    }

    [Fact]
    public async Task An_action_reads_a_header_and_a_bodiless_answer()
    {
        _transport.Then(HttpStatusCode.Created, with: r => r.Headers.Location = new Uri("https://vendor.test/v1/carts/9")).Then(HttpStatusCode.NoContent);
        var vendor = Vendor();

        var cart = await Charging(() => vendor.CreateAsync("cart-1", Ct));
        var forgotten = await Charging(() => vendor.ForgetAsync("o-1", Ct));

        Assert.Equal("https://vendor.test/v1/carts/9", cart.Value);
        Assert.Equal(Unit.Value, forgotten.Value);
        Assert.Equal([null, null], _transport.Sent.Select(s => s.Body));
    }

    [Fact]
    public async Task A_body_its_record_wont_read_tells_neither_the_caller_nor_the_log_what_it_held()
    {
        _transport.Then(HttpStatusCode.OK, """{"by_email":{"ada@example.com":"not a number"}}""")
            .Then(HttpStatusCode.OK, """{"value":"sk_live_4242"}""");
        var vendor = Vendor();

        var prices = await vendor.PricesAsync(Ct);
        var token = await vendor.TokenAsync(Ct);

        Assert.All([prices.Error!, token.Error!], e =>
        {
            Assert.Equal(LeveeErrors.ProviderUnexpectedResponse, e.Code);
            Assert.DoesNotContain("ada@example.com", e.Message, StringComparison.Ordinal);
            Assert.DoesNotContain("sk_live", e.Message, StringComparison.Ordinal);
            Assert.DoesNotContain("$", e.Message, StringComparison.Ordinal);
        });
        Assert.Contains(_logs.Entries, e => e.Message.Contains("isn't its Prices: JsonException (call", StringComparison.Ordinal));
        Assert.Contains(_logs.Entries, e => e.Message.Contains("isn't its Token: ArgumentException (call", StringComparison.Ordinal));
    }

    /// <summary>
    /// Whatever reading a vendor's body throws, of whatever kind (a record's constructor refusing a value), is answered as an
    /// answer not read: it never escapes to the dispatcher, whose log of a bug would quote it.
    /// </summary>
    [Fact]
    public async Task A_record_that_refuses_what_it_was_sent_with_any_exception_is_an_answer_not_read_never_a_thrown_message()
    {
        _transport.Then(HttpStatusCode.OK, """{"holder":"al"}""");

        var badge = await Vendor().BadgeAsync(Ct);

        Assert.Equal(LeveeErrors.ProviderUnexpectedResponse, badge.Error!.Code);
        Assert.DoesNotContain("al is", badge.Error.Message, StringComparison.Ordinal);
        Assert.Contains(_logs.Entries, e => e.Message.Contains("isn't its Badge: InvalidOperationException (call", StringComparison.Ordinal));
        Assert.All(_logs.Written, w => Assert.DoesNotContain("too short", w, StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_refusal_the_action_reads_is_the_vendor_answering_as_documented_not_failing()
    {
        _transport.Then(HttpStatusCode.UnprocessableEntity, """{"message":"discontinued"}""");

        await Vendor().FindAsync("p", Ct);

        var ended = Assert.Single(_logs.Entries, e => e.Message.Contains("failed with", StringComparison.Ordinal));
        Assert.Equal(LogLevel.Information, ended.Level);
        Assert.Contains("failed with part.refused", ended.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task What_an_actions_read_throws_is_its_own_bug_never_the_vendors_failure()
    {
        _transport.Then(HttpStatusCode.OK, """{"part_number":"p","price":2}""");

        await Assert.ThrowsAsync<IOException>(() => Vendor().FaultyAsync(Ct));
        Assert.Single(_transport.Sent);
    }

    [Fact]
    public async Task A_body_an_actions_own_read_reads_is_one_of_the_vendors_records_too()
    {
        _transport.Then(HttpStatusCode.OK, "\"ada@example.com\"");

        var thrown = await Assert.ThrowsAsync<InvalidOperationException>(() => Vendor().TextAsync(Ct));

        Assert.Contains("String is sent or read as a vendor's body", thrown.Message, StringComparison.Ordinal);
    }
}
