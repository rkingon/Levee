using System.Net;
using Levee.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Levee.Tests;

public sealed partial class ProviderTests
{
    [Fact]
    public async Task A_credential_chosen_per_call_is_sent_on_every_attempt_names_its_connection_and_is_never_told()
    {
        using var heard = Traced.Start();
        var ledger = new Ledger(_transport);
        _transport.Then(HttpStatusCode.OK, """{"part_number":"p","price":2}""").Then(HttpStatusCode.OK, """{"part_number":"p","price":2}""");
        var vendor = Vendor(more: s => s.AddSingleton<IBilledSendLedger>(ledger));
        var tenants = ProviderCredential.Bearer("conn-acme", "token-mark");

        await Charging(() => vendor.PriceAsAsync(tenants, Ct));
        await Charging(() => vendor.PriceAsAsync(ProviderCredential.Query("conn-platform", "api_key", "query-mark"), Ct));

        Assert.Equal(["Bearer token-mark", null], _transport.Sent.Select(s => s.Auth));
        Assert.Equal("https://vendor.test/v1/prices/p?api_key=query-mark", _transport.Sent.Last().Uri.AbsoluteUri);
        Assert.Equal(["conn-acme", "conn-platform"], ledger.Started.Select(s => s.Send.Connection));
        Assert.Equal("conn-acme's credential", tenants.ToString());
        Assert.Equal("conn-acme", heard.Spans.First(s => s.DisplayName == "vendor price.as").GetTagItem("levee.provider.connection"));
        var told = _logs.Written.Concat(heard.Spans.SelectMany(s => s.TagObjects.Select(t => $"{t.Value}").Concat(s.Events.SelectMany(e => e.Tags.Select(t => $"{t.Value}")))));
        Assert.All(told, t => Assert.DoesNotContain("-mark", t, StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_credential_in_the_path_is_put_where_the_path_names_it_escaped_names_its_connection_and_is_never_told()
    {
        using var heard = Traced.Start();
        var ledger = new Ledger(_transport);
        _transport.Then(HttpStatusCode.OK, """{"part_number":"p","price":2}""");
        var vendor = Vendor(more: s => s.AddSingleton<IBilledSendLedger>(ledger));

        var addresses = new Addresses();
        var seen = Vendor(client: c => c.AddHttpMessageHandler(() => addresses));

        var quote = await Charging(() => vendor.InfoAsync("90210", ProviderCredential.Path("conn-zip", "path/mark?x#y"), Ct));
        _transport.Then(HttpStatusCode.OK, """{"part_number":"p","price":2}""");
        var handed = await seen.PathedAsync("{credential}/info.json", ProviderCredential.Path("conn-zip", "handed-mark"), Ct);
        _transport.Then(HttpStatusCode.ServiceUnavailable).Then(HttpStatusCode.OK, """{"part_number":"p","price":2}""");
        var retried = await vendor.PathedAsync("{credential}/info.json", ProviderCredential.Path("conn-zip", "retried-mark"), Ct);

        Assert.True(quote.IsSuccess);
        Assert.True(retried.IsSuccess);
        Assert.True(handed.IsSuccess);
        Assert.Equal(["https://vendor.test/v1/path%2Fmark%3Fx%23y/info.json/90210", "https://vendor.test/v1/handed-mark/info.json",
            "https://vendor.test/v1/retried-mark/info.json", "https://vendor.test/v1/retried-mark/info.json"], _transport.Sent.Select(s => s.Uri.AbsoluteUri));
        Assert.Equal(["https://vendor.test/v1/%7Bcredential%7D/info.json"], addresses.Seen);
        Assert.Equal("conn-zip", Assert.Single(ledger.Started).Send.Connection);
        Assert.Equal("conn-zip", heard.Spans.First(s => s.DisplayName == "vendor info").GetTagItem("levee.provider.connection"));
        var told = _logs.Written.Concat(heard.Spans.SelectMany(s => s.TagObjects.Select(t => $"{t.Value}").Concat(s.Events.SelectMany(e => e.Tags.Select(t => $"{t.Value}")))));
        Assert.All(told, t => Assert.DoesNotContain("mark", t, StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_path_credential_without_its_segment_a_segment_without_one_or_a_key_of_dots_is_refused_before_anything_is_sent()
    {
        var vendor = Vendor();
        var key = ProviderCredential.Path("conn-zip", "key-mark");

        var unplaced = await Assert.ThrowsAsync<InvalidOperationException>(() => vendor.PathedAsync("info.json/90210", key, Ct));
        var twice = await Assert.ThrowsAsync<InvalidOperationException>(() => vendor.PathedAsync("{credential}/info/{credential}", key, Ct));
        var queried = await Assert.ThrowsAsync<InvalidOperationException>(() => vendor.PathedAsync("info.json?key={credential}", key, Ct));
        var unfilled = await Assert.ThrowsAsync<InvalidOperationException>(() => vendor.PathedAsync("{credential}/info.json", null, Ct));
        var header = await Assert.ThrowsAsync<InvalidOperationException>(() => vendor.PathedAsync("{credential}/info.json", ProviderCredential.Header("conn-zip", "X-Api-Key", "k"), Ct));
        var dropped = await Assert.ThrowsAsync<InvalidOperationException>(() => vendor.PathedAsync("{credential}/../open", key, Ct));
        var droppedEscaped = await Assert.ThrowsAsync<InvalidOperationException>(() => vendor.PathedAsync("{credential}/%2E%2E/open", key, Ct));

        Assert.Empty(_transport.Sent);
        Assert.All([unplaced, twice, queried, dropped, droppedEscaped], e => Assert.Contains("vendor info.as sends conn-zip's credential in the path, and its path doesn't name {credential} once", e.Message, StringComparison.Ordinal));
        Assert.All([unfilled, header], e => Assert.Contains("vendor info.as's path names {credential}, and it's sent with no credential in the path", e.Message, StringComparison.Ordinal));
        Assert.All([unplaced, twice, queried, unfilled, header, dropped, droppedEscaped], e => Assert.DoesNotContain("mark", e.Message, StringComparison.Ordinal));
        Assert.All(new[] { ".", ".." }, dots => Assert.Throws<ArgumentException>(() => ProviderCredential.Path("conn-zip", dots)));
    }

    [Fact]
    public async Task A_handler_that_moves_a_path_credentials_address_is_refused_at_the_wire()
    {
        var vendor = Vendor(client: c => c.AddHttpMessageHandler(() => new Repath()));

        var moved = await Assert.ThrowsAsync<InvalidOperationException>(() => vendor.PathedAsync("{credential}/info.json", ProviderCredential.Path("conn-zip", "key-mark"), Ct));

        Assert.Empty(_transport.Sent);
        Assert.Contains("vendor info.as's per-call credential, in the path, was changed by a handler", moved.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("key-mark", moved.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_credential_the_vendor_refuses_is_its_own_code_never_transient_on_its_span_and_its_record()
    {
        using var heard = Traced.Start();
        var ledger = new Ledger(_transport);
        _transport.Then(HttpStatusCode.Unauthorized);
        var vendor = Vendor(more: s => s.AddSingleton<IBilledSendLedger>(ledger));

        var refused = await Charging(() => vendor.PriceRefusingAsync(ProviderCredential.Header("conn-acme", "X-Api-Key", "key-mark"), Ct));

        Assert.Equal((ErrorKind.Forbidden, LeveeErrors.ProviderCredentialRefused, false), (refused.Error?.Kind, refused.Error?.Code, refused.Error?.Transient));
        Assert.Equal("vendor price.refusing was answered 401, refusing conn-acme's credential: the token isn't the vendor's.", refused.Error?.Message);
        Assert.Single(_transport.Sent);
        Assert.Equal(new BilledSendEnd(BilledOutcome.Answered, 401, LeveeErrors.ProviderCredentialRefused, MayHaveReached: true, Attempts: 1), Assert.Single(ledger.Ended).End);
        var span = heard.Spans.Single(s => s.DisplayName == "vendor price.refusing");
        Assert.Equal((true, LeveeErrors.ProviderCredentialRefused), (span.GetTagItem("levee.provider.credential_refused"), span.GetTagItem("levee.error.code")));
    }

    [Fact]
    public async Task A_credential_an_exchange_has_is_had_again_once_when_its_refused_and_the_second_send_is_recorded_as_a_retry_of_the_first()
    {
        using var heard = Traced.Start();
        var ledger = new Ledger(_transport);
        _transport.Then(HttpStatusCode.Unauthorized).Then(HttpStatusCode.OK, """{"part_number":"p","price":2}""");
        var vendor = Vendor(more: s => s.AddSingleton<IBilledSendLedger>(ledger));
        var handed = new List<ProviderCredential?>();
        var tokens = new Queue<string>(["stale-mark", "fresh-mark"]);

        var quote = await Charging(() => vendor.PriceExchangedAsync((refused, _) =>
        {
            handed.Add(refused);
            return Task.FromResult(Result<ProviderCredential>.Success(ProviderCredential.Bearer("conn-acme", tokens.Dequeue())));
        }, Ct));

        Assert.True(quote.IsSuccess);
        Assert.Equal(["Bearer stale-mark", "Bearer fresh-mark"], _transport.Sent.Select(s => s.Auth));
        Assert.Null(handed[0]);
        Assert.Equal("conn-acme's credential", handed[1]?.ToString());
        var (first, second) = (ledger.Started.First().Send, ledger.Started.Last().Send);
        Assert.Equal((null, first.Id), (first.RetryOf, second.RetryOf));
        Assert.Equal([(first.Id, 401, LeveeErrors.ProviderCredentialRefused), (second.Id, 200, null)], ledger.Ended.Select(e => (e.Id, e.End.Status ?? 0, e.End.Failure)));
        var spans = heard.Spans.Where(s => s.DisplayName == "vendor price.exchanged").ToList();
        Assert.Equal([true, null], spans.Select(s => s.GetTagItem("levee.provider.credential_refused")));
        Assert.Equal([null, first.Id.ToString()], spans.Select(s => s.GetTagItem("levee.provider.retry_of")));
        Assert.All(spans, s => Assert.Null(s.GetTagItem("levee.error.code")));
        Assert.All(_logs.Written, w => Assert.DoesNotContain("-mark", w, StringComparison.Ordinal));
    }

    [Fact]
    public async Task An_exchange_that_hands_back_the_credential_refused_or_fails_sends_nothing_more_and_a_second_refusal_is_the_calls()
    {
        var ledger = new Ledger(_transport);
        _transport.Then(HttpStatusCode.Unauthorized);
        var vendor = Vendor(more: s => s.AddSingleton<IBilledSendLedger>(ledger));
        // The same header in another case is the same credential: HTTP reads a header's name in any case.
        Task<Result<ProviderCredential>> Same(ProviderCredential? refused, CancellationToken ct) =>
            Task.FromResult(Result<ProviderCredential>.Success(ProviderCredential.Header("conn-acme", refused is null ? "authorization" : "Authorization", "same-mark")));
        var tokens = 0;
        Task<Result<ProviderCredential>> Fresh(ProviderCredential? refused, CancellationToken ct) =>
            Task.FromResult(Result<ProviderCredential>.Success(ProviderCredential.Bearer("conn-acme", $"token-{++tokens}")));
        Task<Result<ProviderCredential>> Failing(ProviderCredential? refused, CancellationToken ct) =>
            Task.FromResult(refused is null ? Result<ProviderCredential>.Success(ProviderCredential.Bearer("conn-acme", "only-mark"))
                : Result<ProviderCredential>.Failure(Error.Unavailable(LeveeErrors.ProviderUnavailable, "The token endpoint is down.")));

        var handedBack = await Charging(() => vendor.PriceExchangedAsync(Same, Ct));
        var sentHandedBack = _transport.Sent.Count;
        var refusedTwice = await Charging(() => vendor.PriceExchangedAsync(Fresh, Ct));
        var sentRefusedTwice = _transport.Sent.Count - sentHandedBack;
        var unhad = await Charging(() => vendor.PriceExchangedAsync(Failing, Ct));
        var none = await Charging(() => vendor.PriceExchangedAsync((_, _) => Task.FromResult(Result<ProviderCredential>.Failure(Error.Forbidden("acme.unconnected", "No connection."))), Ct));

        Assert.Equal((LeveeErrors.ProviderCredentialRefused, 1), (handedBack.Error?.Code, sentHandedBack));
        Assert.Equal((LeveeErrors.ProviderCredentialRefused, 2), (refusedTwice.Error?.Code, sentRefusedTwice));
        Assert.Equal(LeveeErrors.ProviderUnavailable, unhad.Error?.Code);
        Assert.Equal("acme.unconnected", none.Error?.Code);
        Assert.Equal(4, _transport.Sent.Count);
        Assert.Equal(4, ledger.Started.Count);
    }

    [Fact]
    public void A_credential_exchange_beside_a_credential_is_refused_as_a_second_one()
    {
        var both = Assert.Throws<InvalidOperationException>(() => ProviderRequest.Get("a").WithCredential(ProviderCredential.Bearer("conn-acme", "t"))
            .WithCredential((_, _) => Task.FromResult(Result<ProviderCredential>.Success(ProviderCredential.Bearer("conn-acme", "u")))));

        Assert.Contains("A request was given an exchange's credential after conn-acme's", both.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_credential_beside_one_set_by_hand_a_second_one_or_one_named_by_itself_is_refused_before_anything_is_sent()
    {
        var vendor = Vendor();
        var credential = ProviderCredential.Bearer("conn-acme", "token");

        var byHand = await Assert.ThrowsAsync<InvalidOperationException>(() => vendor.PriceAsAndByHandAsync(credential, Ct));

        Assert.Empty(_transport.Sent);
        Assert.Contains("sets Authorization by hand and sends its per-call credential there too", byHand.Message, StringComparison.Ordinal);
        Assert.Contains("A request was given conn-other's credential after conn-acme's",
            Assert.Throws<InvalidOperationException>(() => ProviderRequest.Get("a").WithCredential(credential).WithCredential(ProviderCredential.Bearer("conn-other", "t"))).Message,
            StringComparison.Ordinal);
        Assert.All(new Func<ProviderCredential>[] { () => ProviderCredential.Bearer("same", "same"), () => ProviderCredential.Header("same", "X-Api-Key", "same") },
            make => Assert.Contains("A credential's connection is named by the credential itself", Assert.Throws<InvalidOperationException>(make).Message, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Basic_is_its_username_and_password_or_none_joined_by_a_colon_as_utf8_in_base64_and_never_told()
    {
        using var heard = Traced.Start();
        _transport.Then(HttpStatusCode.OK, """{"part_number":"p","price":2}""").Then(HttpStatusCode.OK, """{"part_number":"p","price":2}""");
        var vendor = Vendor();
        var encoded = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes("acct-mark:pä:ss-mark"));
        var keyOnly = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes("key-mark:"));

        await Charging(() => vendor.PriceAsAsync(ProviderCredential.Basic("conn-acme", "acct-mark", "pä:ss-mark"), Ct));
        await Charging(() => vendor.PriceAsAsync(ProviderCredential.Basic("conn-stripe", "key-mark", ""), Ct));

        Assert.Equal([$"Basic {encoded}", $"Basic {keyOnly}"], _transport.Sent.Select(s => s.Auth));
        var told = _logs.Written.Concat(heard.Spans.SelectMany(s => s.TagObjects.Select(t => $"{t.Value}").Concat(s.Events.SelectMany(e => e.Tags.Select(t => $"{t.Value}")))));
        Assert.All(told, t => Assert.DoesNotContain("-mark", t, StringComparison.Ordinal));
        Assert.All(told, t => Assert.DoesNotContain(encoded, t, StringComparison.Ordinal));
        Assert.All(told, t => Assert.DoesNotContain(keyOnly, t, StringComparison.Ordinal));
    }

    [Fact]
    public void Basic_refuses_a_username_with_a_colon_a_control_character_in_either_and_a_connection_named_by_either()
    {
        Assert.Contains("username holds a colon", Assert.Throws<ArgumentException>(() => ProviderCredential.Basic("conn-acme", "a:b", "p")).Message, StringComparison.Ordinal);
        Assert.Contains("username holds a control character", Assert.Throws<ArgumentException>(() => ProviderCredential.Basic("conn-acme", "a\nb", "p")).Message,
            StringComparison.Ordinal);
        Assert.Contains("password holds a control character", Assert.Throws<ArgumentException>(() => ProviderCredential.Basic("conn-acme", "a", "p\u0001")).Message,
            StringComparison.Ordinal);
        Assert.All(new[] { ("same", "p"), ("u", "same") }, pair => Assert.Contains("A credential's connection is named by the credential itself",
            Assert.Throws<InvalidOperationException>(() => ProviderCredential.Basic("same", pair.Item1, pair.Item2)).Message, StringComparison.Ordinal));
    }

    /// <summary>
    /// The provider's own authentication handler, on the first attempt or only on a retry, never swaps a per-call credential
    /// for its own: the vendor would authenticate another connection than the record names, so the attempt is refused at
    /// the wire.
    /// </summary>
    [Fact]
    public async Task A_handler_that_rewrites_a_per_call_credential_is_refused_at_the_wire_on_any_attempt()
    {
        var every = Vendor(client: c => c.AddHttpMessageHandler(() => new Auth()));
        var rewritten = await Assert.ThrowsAsync<InvalidOperationException>(() => every.QuoteAsAsync(ProviderCredential.Bearer("conn-acme", "tenant-key"), Ct));
        Assert.Empty(_transport.Sent);

        _transport.Then(HttpStatusCode.ServiceUnavailable).Then(HttpStatusCode.OK, """{"part_number":"p","price":2}""");
        var onRetry = Vendor(client: c => c.AddHttpMessageHandler(() => new AuthOnRetry()));
        var retried = await Assert.ThrowsAsync<InvalidOperationException>(() => onRetry.QuoteAsAsync(ProviderCredential.Bearer("conn-acme", "tenant-key"), Ct));

        Assert.Equal(["Bearer tenant-key"], _transport.Sent.Select(s => s.Auth));
        Assert.All([rewritten, retried], e => Assert.Contains("vendor quote.as's per-call credential, in Authorization, was changed by a handler", e.Message, StringComparison.Ordinal));
        Assert.All([rewritten, retried], e => Assert.DoesNotContain("tenant-key", e.Message, StringComparison.Ordinal));
    }
}
