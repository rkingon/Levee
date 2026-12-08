using System.Collections.Concurrent;
using System.Net;
using System.Text;
using Levee.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Levee.Tests;

/// <summary>A credential the vendor reads from several headers together: one connection, every part held, none told.</summary>
public sealed partial class ProviderTests
{
    private static ProviderCredential Account(string sid = "sid-mark", string token = "token-mark") =>
        ProviderCredential.Headers("conn-acme", ("X-Account-Sid", sid), ("X-Auth-Token", token));

    /// <summary>Answers each request <paramref name="status"/>, keeping the credential's two headers as they arrived.</summary>
    private Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> Keeping(ConcurrentQueue<(string? Sid, string? Token)> arrived,
        HttpStatusCode status = HttpStatusCode.OK) => (request, _) =>
    {
        arrived.Enqueue((Value(request, "X-Account-Sid"), Value(request, "X-Auth-Token")));
        return Task.FromResult(new HttpResponseMessage(status)
        {
            Content = status == HttpStatusCode.OK ? new StringContent("""{"part_number":"p","price":2}""", Encoding.UTF8, "application/json") : null,
        });
    };

    private static string? Value(HttpRequestMessage request, string header) => request.Headers.TryGetValues(header, out var values) ? string.Join("|", values) : null;

    [Fact]
    public async Task A_credential_in_several_headers_sends_every_part_on_every_attempt_names_one_connection_and_is_never_told()
    {
        using var heard = Traced.Start();
        var ledger = new Ledger(_transport);
        var arrived = new ConcurrentQueue<(string? Sid, string? Token)>();
        _transport.Then(Keeping(arrived, HttpStatusCode.ServiceUnavailable)).Then(Keeping(arrived)).Then(Keeping(arrived));
        var vendor = Vendor(more: s => s.AddSingleton<IBilledSendLedger>(ledger));

        var quoted = await vendor.QuoteAsAsync(Account(), Ct);
        var billed = await Charging(() => vendor.PriceAsAsync(Account(), Ct));

        Assert.True(quoted.IsSuccess);
        Assert.True(billed.IsSuccess);
        Assert.Equal([("sid-mark", "token-mark"), ("sid-mark", "token-mark"), ("sid-mark", "token-mark")], arrived);
        Assert.Equal("conn-acme", Assert.Single(ledger.Started).Send.Connection);
        Assert.Equal("conn-acme's credential", Account().ToString());
        var told = _logs.Written.Concat(heard.Spans.SelectMany(s => s.TagObjects.Select(t => $"{t.Value}").Concat(s.Events.SelectMany(e => e.Tags.Select(t => $"{t.Value}")))));
        Assert.All(told, t => Assert.DoesNotContain("-mark", t, StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_handler_that_rewrites_one_part_only_is_refused_at_the_wire_naming_that_part_alone()
    {
        var vendor = Vendor(client: c => c.AddHttpMessageHandler(() => new Rewrites("X-Auth-Token")));

        var rewritten = await Assert.ThrowsAsync<InvalidOperationException>(() => vendor.QuoteAsAsync(Account(), Ct));

        Assert.Empty(_transport.Sent);
        Assert.Contains("vendor quote.as's per-call credential, in X-Auth-Token, was changed by a handler", rewritten.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("-mark", rewritten.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_part_set_by_hand_beside_the_credential_is_refused_before_anything_is_sent()
    {
        var vendor = Vendor();

        var byHand = await Assert.ThrowsAsync<InvalidOperationException>(() => vendor.PriceAsWithAsync(Account(), "x-auth-token", Ct));

        Assert.Empty(_transport.Sent);
        Assert.Contains("vendor price.as_with sets X-Auth-Token by hand and sends its per-call credential there too", byHand.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_part_in_the_actions_key_or_send_id_header_is_refused_before_its_billed_record()
    {
        var ledger = new Ledger(_transport);
        var vendor = Vendor(more: s => s.AddSingleton<IBilledSendLedger>(ledger));

        var inKey = await Assert.ThrowsAsync<InvalidOperationException>(() => Charging(() =>
            vendor.ReserveAsAsync(Ordered, ProviderCredential.Headers("conn-acme", ("X-Account-Sid", "sid-mark"), ("idempotency-key", "token-mark")), "k-1", Ct)));
        var inSendId = await Assert.ThrowsAsync<InvalidOperationException>(() => Charging(() =>
            vendor.ReserveAsAsync(Ordered, ProviderCredential.Headers("conn-acme", ("X-Request-Id", "sid-mark"), ("X-Auth-Token", "token-mark")), "k-1", Ct)));

        Assert.Empty(_transport.Sent);
        Assert.Empty(ledger.Started);
        Assert.Contains("vendor reserve.as sends conn-acme's credential in Idempotency-Key, where the action sends its idempotency key", inKey.Message, StringComparison.Ordinal);
        Assert.Contains("vendor reserve.as sends conn-acme's credential in X-Request-Id, where the action sends its send id", inSendId.Message, StringComparison.Ordinal);
        Assert.All([inKey, inSendId], e => Assert.DoesNotContain("-mark", e.Message, StringComparison.Ordinal));
    }

    [Fact]
    public void A_credential_of_no_parts_a_part_named_twice_or_in_a_header_the_trace_is_written_into_is_refused_where_its_made()
    {
        var none = Assert.Throws<ArgumentException>(() => ProviderCredential.Headers("conn-acme"));
        var twice = Assert.Throws<InvalidOperationException>(() => ProviderCredential.Headers("conn-acme", ("X-Auth-Token", "a-mark"), ("x-auth-token", "b-mark")));
        var traced = Assert.Throws<InvalidOperationException>(() => ProviderCredential.Headers("conn-acme", ("X-Account-Sid", "a-mark"), ("traceparent", "b-mark")));
        var baggage = Assert.Throws<InvalidOperationException>(() => ProviderCredential.Header("conn-acme", "Baggage", "b-mark"));
        var named = Assert.Throws<InvalidOperationException>(() => ProviderCredential.Headers("conn-acme", ("X-Account-Sid", "a-mark"), ("X-Auth-Token", "conn-acme")));

        Assert.Contains("conn-acme's credential names X-Auth-Token twice", twice.Message, StringComparison.Ordinal);
        Assert.Contains("conn-acme's credential names traceparent, a header .NET writes the current trace into", traced.Message, StringComparison.Ordinal);
        Assert.Contains("conn-acme's credential names Baggage", baggage.Message, StringComparison.Ordinal);
        Assert.Contains("A credential's connection is named by the credential itself", named.Message, StringComparison.Ordinal);
        Assert.All(new Exception[] { none, twice, traced, baggage, named }, e => Assert.DoesNotContain("-mark", e.Message, StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_credentials_parts_are_its_own_once_made()
    {
        var arrived = new ConcurrentQueue<(string? Sid, string? Token)>();
        _transport.Then(Keeping(arrived));
        (string, string)[] parts = [("X-Account-Sid", "sid-mark"), ("X-Auth-Token", "token-mark")];
        var credential = ProviderCredential.Headers("conn-acme", parts);

        parts[1] = ("X-Auth-Token", "changed-mark");
        await Vendor().QuoteAsAsync(credential, Ct);

        Assert.Equal(("sid-mark", "token-mark"), Assert.Single(arrived));
    }

    /// <summary>The exchange handing back the credential refused, its parts in another order and case, is the same: the vendor would refuse it again.</summary>
    [Fact]
    public async Task An_exchange_that_hands_back_the_refused_credential_reordered_sends_nothing_more()
    {
        var ledger = new Ledger(_transport);
        _transport.Then(HttpStatusCode.Unauthorized);
        var vendor = Vendor(more: s => s.AddSingleton<IBilledSendLedger>(ledger));

        var refused = await Charging(() => vendor.PriceExchangedAsync((handed, _) => Task.FromResult(Result<ProviderCredential>.Success(handed is null
            ? Account()
            : ProviderCredential.Headers("conn-acme", ("x-auth-token", "token-mark"), ("X-ACCOUNT-SID", "sid-mark")))), Ct));

        Assert.Equal(LeveeErrors.ProviderCredentialRefused, refused.Error?.Code);
        Assert.Single(_transport.Sent);
        Assert.Single(ledger.Started);
    }

    [Fact]
    public async Task A_refused_credential_in_several_headers_is_had_again_whole_and_its_resend_is_a_retry_of_the_first()
    {
        var ledger = new Ledger(_transport);
        var arrived = new ConcurrentQueue<(string? Sid, string? Token)>();
        _transport.Then(Keeping(arrived, HttpStatusCode.Unauthorized)).Then(Keeping(arrived));
        var vendor = Vendor(more: s => s.AddSingleton<IBilledSendLedger>(ledger));

        var quote = await Charging(() => vendor.PriceExchangedAsync((handed, _) =>
            Task.FromResult(Result<ProviderCredential>.Success(handed is null ? Account() : Account("sid-fresh", "token-fresh"))), Ct));

        Assert.True(quote.IsSuccess);
        Assert.Equal([("sid-mark", "token-mark"), ("sid-fresh", "token-fresh")], arrived);
        var (first, second) = (ledger.Started.First().Send, ledger.Started.Last().Send);
        Assert.Equal((null, first.Id), (first.RetryOf, second.RetryOf));
        Assert.All(ledger.Started, s => Assert.Equal("conn-acme", s.Send.Connection));
    }
}
