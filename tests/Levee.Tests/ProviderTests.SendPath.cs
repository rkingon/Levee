using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Threading.Channels;
using Levee.Http;
using Microsoft.Extensions.DependencyInjection;
using Polly.Timeout;

namespace Levee.Tests;

/// <summary>The send path's seams: what a call is when no action made it, how long its answer lives, and when an attempt is sent again.</summary>
internal sealed partial class Vendor
{
    /// <summary>A request a vendor's SDK built, sent as the declared action it is.</summary>
    [ProviderAction("sdk.read", Acts.Reads)]
    public async Task<Result<Quote>> TakenReadAsync(HttpRequestMessage message, CancellationToken ct) =>
        await vendor.SendAsync(await ProviderRequest.TakenAsync(message, ct), ProviderActions<Vendor>.Find(nameof(TakenReadAsync)), Quoted, ct);

    /// <summary>A request a vendor's SDK built that no action declares, held to the bound.</summary>
    public async Task<Result<Quote>> BoundedAsync(HttpRequestMessage message, CancellationToken ct) =>
        await vendor.SendAsync(await ProviderRequest.TakenAsync(message, ct), ProviderAction.Bounded("sdk.op"), Quoted, ct);

    [ProviderAction("sdk.order", Acts.ByKey, KeyHeader = "X-Sdk-Key")]
    public async Task<Result<Quote>> TakenOrderAsync(HttpRequestMessage message, string? key, CancellationToken ct)
    {
        var taken = await ProviderRequest.TakenAsync(message, ct);
        return await vendor.SendAsync(key is null ? taken : taken.WithIdempotencyKey(key), ProviderActions<Vendor>.Find(nameof(TakenOrderAsync)), Quoted, ct);
    }

    [ProviderAction("sdk.charge", Acts.ByKey, KeyMember = "request_id")]
    public async Task<Result<Quote>> TakenChargeAsync(HttpRequestMessage message, string key, CancellationToken ct) =>
        await vendor.SendAsync((await ProviderRequest.TakenAsync(message, ct)).WithIdempotencyKey(key), ProviderActions<Vendor>.Find(nameof(TakenChargeAsync)), Quoted, ct);

    [ProviderAction("sdk.refund", Acts.ByKey, KeyQuery = "request_id")]
    public async Task<Result<Quote>> TakenRefundAsync(HttpRequestMessage message, string key, CancellationToken ct) =>
        await vendor.SendAsync((await ProviderRequest.TakenAsync(message, ct)).WithIdempotencyKey(key), ProviderActions<Vendor>.Find(nameof(TakenRefundAsync)), Quoted, ct);

    [ProviderAction("events", Acts.Reads)]
    public Task<Result<OpenAnswer>> EventsAsync(long cap, CancellationToken ct) =>
        vendor.SendAsync(ProviderRequest.Get("events").Streamed(cap), Opened, ct);

    [ProviderAction("events.billed", Acts.Reads, Billed = true)]
    public Task<Result<OpenAnswer>> BilledEventsAsync(CancellationToken ct) => vendor.SendAsync(ProviderRequest.Get("events").Streamed(64 * 1024), Opened, ct);

    [ProviderAction("exchange", Acts.Reads)]
    [UnrepeatableAction]
    public Task<Result<Quote>> SpendAsync(CancellationToken ct) => vendor.SendAsync<Quote>(ProviderRequest.Post("oauth/token"), ct);

    [ProviderAction("watched", Acts.Reads)]
    public Task<Result<Quote>> WatchedAsync(WireSeen seen, CancellationToken ct) => vendor.SendAsync<Quote>(ProviderRequest.Get("parts/w").Watched(seen), ct);

    private static Result<Quote> Quoted(ProviderReply reply) => reply.Status == HttpStatusCode.OK ? reply.Read<Quote>() : reply.Unexpected();

    private static Result<OpenAnswer> Opened(ProviderReply reply) => reply.Status == HttpStatusCode.OK ? reply.Open() : reply.Unexpected();
}

public sealed partial class ProviderTests
{
    private const string Part = """{"part_number":"p","price":2}""";

    private static HttpRequestMessage Sdk(string address, string? json = null, string type = "application/vnd.sdk+json; v=2")
    {
        var message = new HttpRequestMessage(json is null ? HttpMethod.Get : HttpMethod.Post, address) { Version = HttpVersion.Version11 };
        message.Headers.TryAddWithoutValidation("X-Sdk", "acme-sdk/1.2");
        if (json is not null)
        {
            message.Content = new ByteArrayContent(Encoding.UTF8.GetBytes(json));
            message.Content.Headers.TryAddWithoutValidation("Content-Type", type);
        }
        return message;
    }

    [Fact]
    public async Task A_request_its_sdk_built_for_another_origin_is_refused_before_any_handler_sees_it()
    {
        var seen = 0;

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Vendor(client: c => c.AddHttpMessageHandler(() => new Counting(() => seen++))).TakenReadAsync(Sdk("https://elsewhere.test/v1/parts/p"), Ct));

        Assert.Contains("away from its provider's origin", refused.Message, StringComparison.Ordinal);
        Assert.Equal((0, 0), (seen, _transport.Sent.Count));
    }

    [Fact]
    public async Task A_request_its_sdk_built_is_sent_again_as_its_declared_action_with_its_bytes_and_content_headers_as_they_were()
    {
        var types = new ConcurrentQueue<string?>();
        _transport.Then((request, _) =>
        {
            types.Enqueue(request.Content?.Headers.ContentType?.ToString());
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
        }).Then((request, _) =>
        {
            types.Enqueue(request.Content?.Headers.ContentType?.ToString());
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Part, Encoding.UTF8, "application/json") });
        });

        var quote = await Vendor().TakenReadAsync(Sdk("https://vendor.test/v1/parts/p", """{"q":"p"}"""), Ct);

        Assert.True(quote.IsSuccess, quote.IsSuccess ? null : quote.Error.Message);
        Assert.Equal(["""{"q":"p"}""", """{"q":"p"}"""], _transport.Sent.Select(s => s.Body));
        Assert.Equal(["application/vnd.sdk+json; v=2", "application/vnd.sdk+json; v=2"], types);
    }

    [Fact]
    public async Task A_bounded_send_is_tried_again_after_a_failure_before_the_wire_and_never_after_it_reached_the_vendor()
    {
        var failing = 1;
        _transport.Then(HttpStatusCode.ServiceUnavailable).Then(HttpStatusCode.OK, Part);

        var quote = await Charging(() => Vendor(client: c => c.AddHttpMessageHandler(() => new FailsBeforeTheWire(() => failing-- > 0)))
            .BoundedAsync(Sdk("https://vendor.test/v1/things", """{"a":1}"""), Ct));

        Assert.Equal(LeveeErrors.ProviderUnavailable, quote.Error?.Code);
        Assert.Single(_transport.Sent);
    }

    [Fact]
    public async Task A_bounded_send_is_held_to_an_external_operation_and_never_sent_from_a_discard()
    {
        _transport.Then(HttpStatusCode.OK, Part);
        var vendor = Vendor();

        var outside = await Assert.ThrowsAsync<InvalidOperationException>(() => vendor.BoundedAsync(Sdk("https://vendor.test/v1/things"), Ct));
        var discard = Running("probe.charge");
        typeof(OperationContext).GetProperty("Discarding", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.SetValue(discard, true);
        InvalidOperationException fromDiscard;
        using (AmbientOperation.Enter(discard))
        {
            fromDiscard = await Assert.ThrowsAsync<InvalidOperationException>(() => vendor.BoundedAsync(Sdk("https://vendor.test/v1/things"), Ct));
        }
        Assert.Empty(_transport.Sent);
        var sent = await Charging(() => vendor.BoundedAsync(Sdk("https://vendor.test/v1/things"), Ct));

        Assert.Contains("vendor sdk.op changes the vendor's state (Acts.Idempotently), and is sent outside any operation's handler", outside.Message, StringComparison.Ordinal);
        Assert.Contains("is sent from a job's discard", fromDiscard.Message, StringComparison.Ordinal);
        Assert.True(sent.IsSuccess);
        Assert.Single(_transport.Sent);
    }

    [Fact]
    public async Task A_keyed_request_its_sdk_built_is_sent_under_the_apps_stable_key_once_and_refused_with_none_or_another()
    {
        _transport.Then(HttpStatusCode.ServiceUnavailable).Then(HttpStatusCode.OK, Part);
        var vendor = Vendor();
        HttpRequestMessage Keyed(string? key)
        {
            var message = Sdk("https://vendor.test/v1/orders", """{"a":1}""");
            if (key is not null)
            {
                message.Headers.Add("X-Sdk-Key", key);
            }
            return message;
        }

        var sent = await Charging(() => vendor.TakenOrderAsync(Keyed("send-1"), "send-1", Ct));
        var missing = await Assert.ThrowsAsync<InvalidOperationException>(() => Charging(() => vendor.TakenOrderAsync(Keyed(null), "send-1", Ct)));
        var unkeyed = await Assert.ThrowsAsync<InvalidOperationException>(() => Charging(() => vendor.TakenOrderAsync(Keyed("send-1"), null, Ct)));
        var other = await Assert.ThrowsAsync<InvalidOperationException>(() => Charging(() => vendor.TakenOrderAsync(Keyed("sdk-made"), "send-1", Ct)));

        Assert.True(sent.IsSuccess, sent.IsSuccess ? null : sent.Error.Message);
        Assert.Equal(2, _transport.Sent.Count);
        Assert.Equal([1, 1], _transport.ApiKeys.Select(_ => 1));
        Assert.All([missing, unkeyed], e => Assert.StartsWith("vendor sdk.order is held to its key, and was sent with none", e.Message, StringComparison.Ordinal));
        Assert.StartsWith("vendor sdk.order is held to its key, and the request its vendor's SDK built carries another in X-Sdk-Key", other.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("sdk-made", other.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_taken_requests_key_in_its_header_reaches_the_wire_once_and_a_handler_that_changes_it_sends_nothing()
    {
        var keys = new ConcurrentQueue<string[]>();
        _transport.Then((request, _) =>
        {
            keys.Enqueue(request.Headers.TryGetValues("X-Sdk-Key", out var values) ? [.. values] : []);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Part, Encoding.UTF8, "application/json") });
        });
        var message = Sdk("https://vendor.test/v1/orders", """{"a":1}""");
        message.Headers.Add("X-Sdk-Key", "send-1");

        var sent = await Charging(() => Vendor().TakenOrderAsync(message, "send-1", Ct));
        var rewritten = Sdk("https://vendor.test/v1/orders", """{"a":1}""");
        rewritten.Headers.Add("X-Sdk-Key", "send-1");
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => Charging(() =>
            Vendor(client: c => c.AddHttpMessageHandler(() => new Rekeys("X-Sdk-Key"))).TakenOrderAsync(rewritten, "send-1", Ct)));

        Assert.True(sent.IsSuccess);
        Assert.Equal(["send-1"], Assert.Single(keys));
        Assert.Contains("idempotency key, in X-Sdk-Key, was changed by a handler", refused.Message, StringComparison.Ordinal);
        Assert.Single(_transport.Sent);
    }

    [Fact]
    public async Task A_taken_requests_key_in_its_body_holds_its_bytes_across_a_retry_and_a_handler_that_rewrites_it_sends_nothing()
    {
        _transport.Then(HttpStatusCode.ServiceUnavailable).Then(HttpStatusCode.OK, Part);
        const string body = """{"request_id":"send-1","amount":1}""";

        var sent = await Charging(() => Vendor().TakenChargeAsync(Sdk("https://vendor.test/v1/charges", body, "application/json"), "send-1", Ct));
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => Charging(() =>
            Vendor(client: c => c.AddHttpMessageHandler(() => new RewritesKey())).TakenChargeAsync(Sdk("https://vendor.test/v1/charges", body, "application/json"), "send-1", Ct)));

        Assert.True(sent.IsSuccess, sent.IsSuccess ? null : sent.Error.Message);
        Assert.Equal([body, body], _transport.Sent.Select(s => s.Body));
        Assert.Contains("idempotency key, in the body's request_id, was changed by a handler", refused.Message, StringComparison.Ordinal);
        Assert.Equal(2, _transport.Sent.Count);
    }

    [Fact]
    public async Task A_streamed_answers_first_bytes_are_read_before_its_last_are_written()
    {
        var body = new Gated();
        _transport.Then((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = body }));
        body.Write("first ");

        var answer = (await Vendor().EventsAsync(1024 * 1024, Ct)).Value;
        using (answer)
        {
            var first = new byte[64];
            var read = await answer.Body.ReadAsync(first, Ct);
            body.Write("last");
            body.End();
            var rest = await new StreamReader(answer.Body).ReadToEndAsync(Ct);

            Assert.Equal("first last", Encoding.UTF8.GetString(first, 0, read) + rest);
        }
        Assert.True(body.Disposed);
    }

    [Fact]
    public async Task A_streamed_answer_that_breaks_before_its_first_byte_is_tried_again_and_one_that_breaks_after_it_never_is()
    {
        var broken = new Gated();
        broken.Fail(new IOException("reset before a byte"));
        var whole = new Gated();
        whole.Write("ok");
        whole.End();
        var after = new Gated();
        after.Write("a");
        after.Fail(new IOException("reset after a byte"));
        _transport.Then((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = broken }))
            .Then((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = whole }))
            .Then((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = after }));
        var vendor = Vendor();

        using var retried = (await vendor.EventsAsync(1024, Ct)).Value;
        var answered = await new StreamReader(retried.Body).ReadToEndAsync(Ct);
        using var cut = (await vendor.EventsAsync(1024, Ct)).Value;
        var one = new byte[8];
        var read = await cut.Body.ReadAsync(one, Ct);
        var breaks = await Assert.ThrowsAsync<HttpRequestException>(async () => _ = await cut.Body.ReadAsync(one, Ct) > 0);

        Assert.Equal("ok", answered);
        Assert.Equal("a", Encoding.UTF8.GetString(one, 0, read));
        Assert.Equal("reset after a byte", breaks.InnerException?.Message);
        Assert.Equal(3, _transport.Sent.Count);
    }

    [Fact]
    public async Task A_streamed_answer_its_reader_stops_reading_ends_its_call_once_and_its_billed_send_is_the_vendors_answer()
    {
        using var traced = Traced.Start();
        var ledger = new Ledger(_transport);
        var body = new Gated();
        body.Write("one chunk");
        _transport.Then((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = body }));

        var answer = (await Charging(() => Vendor(more: s => s.AddSingleton<IBilledSendLedger>(ledger)).BilledEventsAsync(Ct))).Value;
        Assert.DoesNotContain(traced.Spans, s => s.DisplayName == "vendor events.billed");
        Assert.True(await answer.Body.ReadAsync(new byte[64], Ct) > 0);
        answer.Dispose();
        answer.Dispose();

        var span = Assert.Single(traced.Spans, s => s.DisplayName == "vendor events.billed");
        Assert.Null(span.GetTagItem("levee.error.code"));
        Assert.True(body.Disposed);
        Assert.Equal(new BilledSendEnd(BilledOutcome.Answered, 200, null, MayHaveReached: true, Attempts: 1), Assert.Single(ledger.Ended).End);
    }

    [Fact]
    public async Task A_streamed_answer_read_past_its_cap_fails_its_reader_and_its_call_as_one_not_read()
    {
        using var traced = Traced.Start();
        var body = new Gated();
        body.Write(new string('x', 900));
        _transport.Then((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = body }));

        using var answer = (await Vendor().EventsAsync(1024, Ct)).Value;
        body.Write(new string('x', 900));
        body.End();
        await Assert.ThrowsAsync<AnswerTooLargeException>(() => new StreamReader(answer.Body).ReadToEndAsync(Ct));

        Assert.Equal(LeveeErrors.ProviderUnexpectedResponse, Assert.Single(traced.Spans, s => s.DisplayName == "vendor events").GetTagItem("levee.error.code"));
    }

    [Fact]
    public async Task A_streamed_answer_that_only_writes_itself_is_read_no_further_than_its_reader_asks_and_stops_as_its_answer_is_let_go()
    {
        var written = 0L;
        _transport.Then((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new WritesWithoutEnd(n => Interlocked.Add(ref written, n)) }));

        var answer = (await Vendor().EventsAsync(256L * 1024 * 1024, Ct)).Value;
        Assert.True(await answer.Body.ReadAsync(new byte[16], Ct) > 0);
        await Task.Delay(100, Ct);
        var ahead = Interlocked.Read(ref written);
        answer.Dispose();
        await Task.Delay(100, Ct);
        var stopped = Interlocked.Read(ref written);
        await Task.Delay(100, Ct);

        Assert.InRange(ahead, 1, 128 * 1024);
        Assert.Equal(stopped, Interlocked.Read(ref written));
    }

    [Fact]
    public async Task A_streamed_answer_its_caller_stops_waiting_on_ends_cancelled_and_one_its_holder_times_out_ends_unavailable()
    {
        using var traced = Traced.Start();
        var cancelled = new Gated();
        cancelled.Write("a");
        var idle = new Gated();
        idle.Write("a");
        _transport.Then((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = cancelled }))
            .Then((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = idle }));
        var vendor = Vendor();

        using (var answer = (await vendor.EventsAsync(1024, Ct)).Value)
        {
            Assert.True(await answer.Body.ReadAsync(new byte[8], Ct) > 0);
            using var stop = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => _ = await answer.Body.ReadAsync(new byte[8], stop.Token) > 0);
        }
        using (var answer = (await vendor.EventsAsync(1024, Ct)).Value)
        {
            Assert.True(await answer.Body.ReadAsync(new byte[8], Ct) > 0);
            answer.Fail(new TimeoutRejectedException());
        }

        Assert.Equal([LeveeErrors.Cancelled, LeveeErrors.ProviderUnavailable],
            traced.Spans.Where(s => s.DisplayName == "vendor events").Select(s => (string?)s.GetTagItem("levee.error.code")));
        Assert.True(cancelled.Disposed && idle.Disposed);
        Assert.Equal(2, _transport.Sent.Count);
    }

    [Fact]
    public async Task A_streamed_answer_whose_holder_lets_go_of_its_response_alone_ends_its_call_once()
    {
        using var traced = Traced.Start();
        var body = new Gated();
        body.Write("a");
        _transport.Then((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = body }));

        var response = (await Vendor().EventsAsync(1024, Ct)).Value.Response;
        response.Dispose();
        response.Dispose();

        Assert.Single(traced.Spans, s => s.DisplayName == "vendor events");
        Assert.True(body.Disposed);
    }

    [Fact]
    public async Task A_streamed_calls_answer_it_doesnt_open_is_read_whole_as_any_is()
    {
        using var traced = Traced.Start();
        _transport.Then(HttpStatusCode.NotFound, """{"message":"none"}""");

        var missing = await Vendor().EventsAsync(1024, Ct);

        Assert.Equal(LeveeErrors.ProviderUnexpectedResponse, missing.Error?.Code);
        Assert.Single(traced.Spans, s => s.DisplayName == "vendor events");
    }

    [Fact]
    public async Task An_exchange_that_may_never_be_sent_twice_is_tried_again_only_before_the_wire()
    {
        var failing = 1;
        _transport.Then(HttpStatusCode.ServiceUnavailable).Then(HttpStatusCode.OK, Part);

        var reached = await Vendor().SpendAsync(Ct);
        var before = await Vendor(client: c => c.AddHttpMessageHandler(() => new FailsBeforeTheWire(() => failing-- > 0))).SpendAsync(Ct);

        Assert.Equal(LeveeErrors.ProviderUnavailable, reached.Error?.Code);
        Assert.True(before.IsSuccess);
        Assert.Equal(2, _transport.Sent.Count);
    }

    [Fact]
    public async Task An_exchange_that_may_never_be_sent_twice_a_wrapper_of_the_primary_hands_over_twice_reaches_the_transport_once()
    {
        _transport.Then(HttpStatusCode.OK, Part);

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Vendor(client: c => c.ConfigurePrimaryHttpMessageHandler(() => new HandsOverTwice { InnerHandler = _transport })).SpendAsync(Ct));

        Assert.StartsWith("vendor exchange is never sent again once it may have reached the vendor, and a handler of the provider's sent one attempt of it to the vendor twice",
            refused.Message, StringComparison.Ordinal);
        Assert.Single(_transport.Sent);
    }

    [Fact]
    public async Task A_send_tells_whether_it_reached_the_wire_where_its_failures_answer_alike()
    {
        _transport.Throws(new HttpRequestException(HttpRequestError.ResponseEnded)).Then(HttpStatusCode.OK, """{"unexpected":true}""");
        var (unsent, reached, unread) = (new WireSeen(), new WireSeen(), new WireSeen());

        var before = await Vendor(o => o.Retries = 0, client: c => c.AddHttpMessageHandler(() => new FailsBeforeTheWire(() => true))).WatchedAsync(unsent, Ct);
        var after = await Vendor(o => o.Retries = 0).WatchedAsync(reached, Ct);
        var answered = await Vendor(o => o.Retries = 0).WatchedAsync(unread, Ct);

        Assert.Equal([LeveeErrors.ProviderUnavailable, LeveeErrors.ProviderUnavailable, LeveeErrors.ProviderUnexpectedResponse],
            new[] { before, after, answered }.Select(r => r.Error?.Code));
        Assert.Equal([(false, null), (true, null), (true, 200)], new[] { unsent, reached, unread }.Select(s => (s.Reached, s.Status)));
    }

    [Fact]
    public async Task A_taken_requests_key_in_its_query_or_its_form_is_held_and_its_version_kept()
    {
        var versions = new ConcurrentQueue<(Version, HttpVersionPolicy)>();
        _transport.Then((request, _) =>
        {
            versions.Enqueue((request.Version, request.VersionPolicy));
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Part, Encoding.UTF8, "application/json") });
        });
        var queried = Sdk("https://vendor.test/v1/refunds?request_id=send-1");
        queried.Version = HttpVersion.Version20;
        queried.VersionPolicy = HttpVersionPolicy.RequestVersionExact;

        var refunded = await Charging(() => Vendor().TakenRefundAsync(queried, "send-1", Ct));
        var formed = await Charging(() => Vendor().TakenChargeAsync(Sdk("https://vendor.test/v1/charges", "amount=1&request_id=send-1", "application/x-www-form-urlencoded"),
            "send-1", Ct));

        Assert.True(refunded.IsSuccess && formed.IsSuccess);
        Assert.Equal((HttpVersion.Version20, HttpVersionPolicy.RequestVersionExact), versions.First());
        Assert.Equal("https://vendor.test/v1/refunds?request_id=send-1", _transport.Sent.First().Uri.AbsoluteUri);
    }

    [Theory]
    [InlineData("""{"request_id":"send-1","request_id":7}""")]
    [InlineData("""{"request_id":"send-1","request_id":"send-1"}""")]
    [InlineData("""{"request_id":null}""")]
    public async Task A_taken_requests_key_its_body_carries_more_than_once_or_not_as_text_is_another_key(string body)
    {
        var other = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Charging(() => Vendor().TakenChargeAsync(Sdk("https://vendor.test/v1/charges", body, "application/json"), "send-1", Ct)));

        Assert.StartsWith("vendor sdk.charge is held to its key, and the request its vendor's SDK built carries another in the body's request_id", other.Message,
            StringComparison.Ordinal);
        Assert.Empty(_transport.Sent);
    }

    [Fact]
    public async Task A_streamed_calls_refusal_is_read_whole_within_its_attempt_so_one_that_stalls_is_out_of_time()
    {
        var stalls = new Gated();
        stalls.Write("{");
        _transport.Then((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadRequest) { Content = stalls }));

        var refused = await Vendor(o => (o.Retries, o.AttemptTimeout, o.TotalTimeout) = (0, TimeSpan.FromMilliseconds(200), TimeSpan.FromSeconds(1))).EventsAsync(1024, Ct);

        Assert.Equal(LeveeErrors.ProviderUnavailable, refused.Error?.Code);
        Assert.True(stalls.Disposed);
    }

    [Fact]
    public async Task A_streamed_answer_a_handler_of_the_apps_buffered_ends_its_call_once_its_handed_on()
    {
        using var stopped = Stops();
        var body = new Gated();
        body.Write("whole");
        body.End();
        _transport.Then((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = body }));

        using (var answer = (await Vendor(client: c => c.AddHttpMessageHandler(() => new Buffers())).EventsAsync(1024, Ct)).Value)
        {
            Assert.Equal("whole", await new StreamReader(answer.Body).ReadToEndAsync(Ct));
        }

        Assert.Equal([("vendor events", null)], stopped.Of("vendor events"));
    }

    [Fact]
    public async Task A_streamed_2xx_its_read_doesnt_take_ends_with_the_send_as_what_the_read_answered()
    {
        using var stopped = Stops();
        _transport.Then(HttpStatusCode.NoContent);

        var none = await Vendor().EventsAsync(1024, Ct);

        Assert.Equal(LeveeErrors.ProviderUnexpectedResponse, none.Error?.Code);
        Assert.Equal([("vendor events", LeveeErrors.ProviderUnexpectedResponse)], stopped.Of("vendor events"));
    }

    [Fact]
    public async Task A_streamed_answer_let_go_of_by_its_content_its_body_and_its_response_ends_its_call_once()
    {
        using var stopped = Stops();
        var first = new Gated();
        first.Write("a");
        var second = new Gated();
        second.Write("a");
        _transport.Then((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = first }))
            .Then((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = second }));
        var vendor = Vendor();

        var answer = (await vendor.EventsAsync(1024, Ct)).Value;
        answer.Response.Content.Dispose();
        answer.Dispose();
        var bodied = (await vendor.EventsAsync(1024, Ct)).Value;
        await bodied.Body.DisposeAsync();

        Assert.Equal([("vendor events", null), ("vendor events", null)], stopped.Of("vendor events"));
        Assert.True(first.Disposed && second.Disposed);
    }

    private static Stopping Stops() => new();

    /// <summary>
    /// Each of Levee's spans of the test's own trace as it stops, its name and its error code as they were then: tests run at
    /// once, as <see cref="Traced"/> has it.
    /// </summary>
    private sealed class Stopping : IDisposable
    {
        private readonly ConcurrentQueue<(string Name, string? Code)> _stopped = new();
        private readonly Activity _root = new Activity("test").SetIdFormat(ActivityIdFormat.W3C).Start();
        private readonly ActivityListener _listener;

        public Stopping()
        {
            var trace = _root.TraceId;
            _listener = new ActivityListener
            {
                ShouldListenTo = s => s.Name == LeveeTelemetry.ActivitySourceName,
                Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
                ActivityStopped = a =>
                {
                    if (a.TraceId == trace)
                    {
                        _stopped.Enqueue((a.DisplayName, (string?)a.GetTagItem("levee.error.code")));
                    }
                },
            };
            ActivitySource.AddActivityListener(_listener);
        }

        public IEnumerable<(string Name, string? Code)> Of(string name) => _stopped.Where(s => s.Name == name);

        public void Dispose()
        {
            _root.Stop();
            _listener.Dispose();
        }
    }

    /// <summary>A handler of the app's that reads every answer whole before handing it back.</summary>
    private sealed class Buffers : DelegatingHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var response = await base.SendAsync(request, cancellationToken);
            await response.Content.LoadIntoBufferAsync(cancellationToken);
            return response;
        }
    }

    /// <summary>A handler that runs for each attempt, counted.</summary>
    private sealed class Counting(Action counted) : DelegatingHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            counted();
            return base.SendAsync(request, cancellationToken);
        }
    }

    /// <summary>An authentication handler whose token endpoint can't be reached, while <c>fails</c> says so: nothing leaves.</summary>
    private sealed class FailsBeforeTheWire(Func<bool> fails) : DelegatingHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            fails() ? throw new HttpRequestException(HttpRequestError.ConnectionError, "the token endpoint is down") : base.SendAsync(request, cancellationToken);
    }

    /// <summary>A handler that sets the request's key to its own.</summary>
    private sealed class Rekeys(string header) : DelegatingHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            request.Headers.Remove(header);
            request.Headers.Add(header, "mine");
            return base.SendAsync(request, cancellationToken);
        }
    }

    /// <summary>A handler that writes the request's body afresh, the key in it its own.</summary>
    private sealed class RewritesKey : DelegatingHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            request.Content = new StringContent("""{"request_id":"mine","amount":1}""", Encoding.UTF8, "application/json");
            return base.SendAsync(request, cancellationToken);
        }
    }

    /// <summary>A wrapper of the primary handler that hands each request it's given to the transport twice.</summary>
    private sealed class HandsOverTwice : DelegatingHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            (await base.SendAsync(request, cancellationToken)).Dispose();
            return await base.SendAsync(request, cancellationToken);
        }
    }

    /// <summary>A body the test writes as it goes: each chunk, a failure, or its end.</summary>
    private sealed class Gated : HttpContent
    {
        private readonly Channel<object> _chunks = Channel.CreateUnbounded<object>();

        public bool Disposed { get; private set; }

        public void Write(string text) => _chunks.Writer.TryWrite(Encoding.UTF8.GetBytes(text));

        public void Fail(Exception failure) => _chunks.Writer.TryWrite(failure);

        public void End() => _chunks.Writer.TryComplete();

        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken cancellationToken)
        {
            await foreach (var chunk in _chunks.Reader.ReadAllAsync(cancellationToken))
            {
                if (chunk is Exception failure)
                {
                    throw failure;
                }
                await stream.WriteAsync((byte[])chunk, cancellationToken);
                await stream.FlushAsync(cancellationToken);
            }
        }

        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) => SerializeToStreamAsync(stream, context, CancellationToken.None);

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }

        protected override void Dispose(bool disposing)
        {
            Disposed = true;
            base.Dispose(disposing);
        }
    }

    /// <summary>Content that writes itself without end and can't say its length.</summary>
    private sealed class WritesWithoutEnd(Action<int> wrote) : HttpContent
    {
        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken cancellationToken)
        {
            var chunk = new byte[4096];
            while (true)
            {
                await stream.WriteAsync(chunk, cancellationToken);
                await stream.FlushAsync(cancellationToken);
                wrote(chunk.Length);
            }
        }

        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) => SerializeToStreamAsync(stream, context, CancellationToken.None);

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }
}
