using System.Net;
using System.Text;
using Levee.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;

namespace Levee.Tests;

/// <summary>Actions whose answers stream: server-sent events read as they arrive.</summary>
internal sealed partial class Vendor
{
    [ProviderAction("chat", Acts.Reads)]
    public Task<Result<ProviderStream<Delta>>> ChatAsync(CancellationToken ct) => vendor.StreamAsync<Delta>(ProviderRequest.Post("chat"), ct);

    [ProviderAction("chat.billed", Acts.Reads, Billed = true)]
    public Task<Result<ProviderStream<Delta>>> BilledChatAsync(CancellationToken ct) => vendor.StreamAsync<Delta>(ProviderRequest.Post("chat"), ct);

    [ProviderAction("messages", Acts.Reads)]
    public Task<Result<ProviderStream<string>>> MessagesAsync(bool endsWithEvent, CancellationToken ct) =>
        vendor.StreamAsync(ProviderRequest.Post("messages"), reply => reply.Status switch
        {
            HttpStatusCode.OK => reply.Events<string>(e => e.Name switch
            {
                "delta" or "message" when !e.DataIs("[DONE]") => e.Read<Delta>().Map(d => $"{e.Name}:{d.Text}"),
                "meta" => e.Skip(),
                "error" => e.BrokeOff("overloaded"),
                "refusal" => Error.Validation("chat.refused", "Refused."),
                "throws" => throw new InvalidOperationException("the read's own bug"),
                _ when e.DataIs("[DONE]") => e.End(),
                _ => e.Unexpected(),
            }, endsWithEvent),
            _ => reply.Unexpected(),
        }, ct);

    [ProviderAction("words", Acts.Reads)]
    public Task<Result<ProviderStream<string>>> WordsAsync(Func<ProviderEvent, EventRead<string>> read, CancellationToken ct) =>
        vendor.StreamAsync(ProviderRequest.Post("words"), reply => reply.Status == HttpStatusCode.OK ? reply.Events(read) : reply.Unexpected(), ct);

    [ProviderAction("chat.dropped", Acts.Reads)]
    public Task<Result<int>> DroppedAsync(CancellationToken ct) =>
        vendor.StreamAsync(ProviderRequest.Post("chat"), reply =>
        {
            _ = reply.Events<Delta>();
            return Result<int>.Success(1);
        }, ct);

    [ProviderAction("chat.once", Acts.Once)]
    public Task<Result<ProviderStream<Delta>>> OnceChatAsync(string key, CancellationToken ct) =>
        vendor.StreamAsync<Delta>(ProviderRequest.Post("chat").WithIdempotencyKey(key), ct);

    /// <summary>Its credential had by an exchange, and an answer of 202 read as its credential refused, the stream's bytes arrived.</summary>
    [ProviderAction("chat.exchanged", Acts.Reads)]
    public Task<Result<int>> ExchangedChatAsync(ProviderCredentialExchange exchange, CancellationToken ct) =>
        vendor.StreamAsync(ProviderRequest.Post("chat").WithCredential(exchange), reply =>
            reply.Status == HttpStatusCode.Accepted ? reply.CredentialRefused() : Result<int>.Success(1), ct);

    [ProviderAction("chat.whole", Acts.Reads)]
    public Task<Result<ProviderStream<Delta>>> WholeChatAsync(CancellationToken ct) => vendor.SendAsync(ProviderRequest.Post("chat"), reply => reply.Events<Delta>(), ct);
}

internal sealed record Delta(string Text);

public sealed partial class ProviderTests
{
    private static HttpResponseMessage EventStream(HttpContent content, HttpStatusCode status = HttpStatusCode.OK)
    {
        content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("text/event-stream") { CharSet = "utf-8" };
        return new HttpResponseMessage(status) { Content = content };
    }

    private static HttpResponseMessage EventStream(string events, HttpStatusCode status = HttpStatusCode.OK) =>
        EventStream(new ByteArrayContent(Encoding.UTF8.GetBytes(events)), status);

    private static readonly TimeSpan Idle = TimeSpan.FromSeconds(30);

    /// <summary>Waits for what the code signals, never for a span of time.</summary>
    private static async Task Until(Func<bool> holds)
    {
        for (var waited = 0; !holds(); waited += 20)
        {
            Assert.True(waited < 10_000, "It never held.");
            await Task.Delay(20, Ct);
        }
    }

    private static async Task<List<T>> All<T>(IAsyncEnumerable<T> stream, CancellationToken ct = default)
    {
        var seen = new List<T>();
        await foreach (var item in stream.WithCancellation(ct))
        {
            seen.Add(item);
        }
        return seen;
    }

    [Fact]
    public async Task A_streamed_answers_events_are_read_as_the_vendors_records_asking_for_events_on_every_attempt()
    {
        using var traced = Traced.Start();
        var accepted = new List<string>();
        _transport.Then((request, _) =>
            {
                accepted.Add(request.Headers.Accept.ToString());
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
            })
            .Then((request, _) =>
            {
                accepted.Add(request.Headers.Accept.ToString());
                return Task.FromResult(EventStream("data: {\"text\":\"Hel\"}\n\ndata: {\"text\":\"lo\"}\n\n"));
            });

        await using var stream = (await Vendor().ChatAsync(Ct)).Value;
        var deltas = await All(stream, Ct);

        Assert.Equal(["Hel", "lo"], deltas.Select(d => d.Text));
        Assert.Equal(["text/event-stream", "text/event-stream"], accepted);
        var span = Assert.Single(traced.Spans, s => s.DisplayName == "vendor chat");
        Assert.Null(span.GetTagItem("levee.error.code"));
        Assert.Equal(2L, span.GetTagItem("levee.provider.stream.events"));
        Assert.Contains(_logs.Written, l => l.Contains("vendor chat streamed 2 events", StringComparison.Ordinal));
        Assert.DoesNotContain(_logs.Written, l => l.Contains("Hel", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Events_are_framed_as_the_spec_reads_them_however_their_bytes_are_split()
    {
        var body = new Gated();
        _transport.Then((_, _) => Task.FromResult(EventStream(body)));
        var accented = Encoding.UTF8.GetBytes("é");
        body.Write([0xEF, 0xBB, 0xBF]);
        body.Write(": a comment\n\nevent: ping\n\nretry: 10\nData: {\"text\":\"ignored\"}\n\n");
        body.Write("event: delta\r\ndata: {\"text\":\"h");
        body.Write(accented[..1]);
        body.Write(accented[1..]);
        body.Write("\"}\r");
        body.Write("\n\r\nevent: meta\r\n\r\nevent:\ndata:{\"text\":\"b\"}\n\nevent: meta\ndata: {}\n\ndata: {\"text\":\ndata: \"multi\"}\n\ndata: {\"text\":\"c\"}\r\rdata: {\"text\":\"unfinished\"}");
        body.End();

        await using var stream = (await Vendor().MessagesAsync(endsWithEvent: false, Ct)).Value;

        Assert.Equal(["delta:hé", "message:b", "message:multi", "message:c"], await All(stream, Ct));
        Assert.Single(_transport.Sent);
    }

    [Fact]
    public async Task Events_framed_from_one_read_go_no_further_once_their_reader_stops_or_the_stream_goes_quiet()
    {
        using var traced = Traced.Start();
        const string Three = "data: {\"text\":\"a\"}\n\ndata: {\"text\":\"b\"}\n\ndata: {\"text\":\"c\"}\n\n";
        var quiet = new Gated();
        quiet.Write(Three);
        _transport.Then((_, _) => Task.FromResult(EventStream(Three))).Then((_, _) => Task.FromResult(EventStream(quiet)));
        var clock = new FakeTimeProvider();
        var vendor = Vendor(o => o.StreamIdleTimeout = Idle, more: s => s.AddSingleton<TimeProvider>(clock));

        using (var stop = new CancellationTokenSource())
        {
            await using var stream = (await vendor.ChatAsync(Ct)).Value;
            var events = stream.GetAsyncEnumerator(stop.Token);
            Assert.True(await events.MoveNextAsync());
            await stop.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => events.MoveNextAsync().AsTask());
            await events.DisposeAsync();
        }
        await using (var stream = (await vendor.ChatAsync(Ct)).Value)
        {
            var events = stream.GetAsyncEnumerator(Ct);
            Assert.True(await events.MoveNextAsync());
            clock.Advance(Idle);
            await Until(() => quiet.Disposed);
            var idle = await Assert.ThrowsAsync<OperationFailedException>(() => events.MoveNextAsync().AsTask());
            Assert.Equal(LeveeErrors.ProviderUnavailable, idle.Error.Code);
            await events.DisposeAsync();
        }

        Assert.Equal([LeveeErrors.Cancelled, LeveeErrors.ProviderUnavailable], traced.Spans.Where(s => s.DisplayName == "vendor chat").Select(s => (string?)s.GetTagItem("levee.error.code")));
    }

    [Fact]
    public async Task An_event_passed_over_is_skipped_and_the_answers_last_word_ends_it_with_the_connection_still_open()
    {
        using var traced = Traced.Start();
        var body = new Gated();
        _transport.Then((_, _) => Task.FromResult(EventStream(body)));
        body.Write("event: meta\ndata: {\"model\":\"m\"}\n\nevent: delta\ndata: {\"text\":\"hi\"}\n\ndata: [DONE]\n\n");

        await using var stream = (await Vendor().MessagesAsync(endsWithEvent: true, Ct)).Value;

        Assert.Equal(["delta:hi"], await All(stream, Ct));
        Assert.Null(Assert.Single(traced.Spans, s => s.DisplayName == "vendor messages").GetTagItem("levee.error.code"));
        Assert.True(body.Disposed);
    }

    [Fact]
    public async Task Every_outcome_of_an_events_read_reaches_its_reader_however_its_word_was_made_and_passed_on()
    {
        using var traced = Traced.Start();
        var body = new Gated();
        _transport.Then((_, _) => Task.FromResult(EventStream(body)));
        body.Write("event: ping\ndata: {}\n\nevent: delta\ndata: {\"text\":\"a\"}\n\nevent: named\ndata: [none]\n\n"
            + "event: again\ndata: {}\n\nevent: delta\ndata: {\"text\":\"b\"}\n\nevent: done\ndata: {\"text\":\"\"}\n\nevent: delta\ndata: {\"text\":\"after\"}\n\n");
        EventRead kept = default;
        static EventRead<string> Never(Delta d) => throw new InvalidOperationException("a word or failure is never mapped");

        await using var stream = (await Vendor().WordsAsync(e =>
        {
            switch (e.Name)
            {
                case "ping":
                    // Kept as any value is: a copy taken from one event still says the same of another.
                    kept = e.Skip();
                    return ((EventRead<Delta>)kept).Bind(Never);
                case "again":
                    var copy = kept;
                    return ((EventRead<Delta>)copy).Map(d => d.Text);
                case "named":
                    return EventRead<string>.Item(e.Name);
                case "done":
                    // A last word the item itself says, passed through what's bound after it.
                    return e.Read<Delta>().Bind(d => d.Text.Length == 0 ? e.End() : EventRead<string>.Item(d.Text)).Bind(t => EventRead<string>.Item(t + "!"));
                default:
                    return e.Read<Delta>().Map(d => d.Text);
            }
        }, Ct)).Value;

        Assert.Equal(["a", "named", "b"], await All(stream, Ct));
        Assert.Null(Assert.Single(traced.Spans, s => s.DisplayName == "vendor words").GetTagItem("levee.error.code"));
        Assert.True(body.Disposed);
    }

    public static TheoryData<string, string> Failures => new()
    {
        { "copied", LeveeErrors.ProviderUnavailable },
        { "like-a-skip", "provider.event_skipped" },
        { "said", "chat.refused" },
        { "mapped", "chat.refused" },
        { "default", LeveeErrors.Internal },
        { "default-word", LeveeErrors.Internal },
        { "default-mapped", LeveeErrors.Internal },
    };

    [Theory]
    [MemberData(nameof(Failures))]
    public async Task No_error_is_a_word_and_a_read_that_says_nothing_fails_as_the_bug_it_is(string name, string code)
    {
        using var traced = Traced.Start();
        _transport.Then((_, _) => Task.FromResult(EventStream($"event: {name}\ndata: {{\"text\":\"refused\"}}\n\nevent: delta\ndata: {{\"text\":\"b\"}}\n\n")));

        await using var stream = (await Vendor().WordsAsync(e => e.Name switch
        {
            "copied" => e.BrokeOff("overloaded") with { Message = "A copy." },
            // Equal to what a skip once was: an error is only ever a failure.
            "like-a-skip" => Error.Conflict("provider.event_skipped", "The event was passed over."),
            "said" => e.Read<Delta>().Bind<string>(d => Error.Validation("chat.refused", d.Text)),
            "mapped" => ((EventRead<Delta>)Error.Validation("chat.refused", "Refused.")).Map<string>(_ => throw new InvalidOperationException("a failure is never mapped")),
            "default" => default(EventRead<string>),
            "default-word" => default(EventRead),
            "default-mapped" => default(EventRead<Delta>).Map(d => d.Text),
            _ => e.Read<Delta>().Map(d => d.Text),
        }, Ct)).Value;
        var refused = await Assert.ThrowsAsync<OperationFailedException>(() => All(stream, Ct));

        Assert.Equal(code, refused.Error.Code);
        Assert.Equal(code, Assert.Single(traced.Spans, s => s.DisplayName == "vendor words").GetTagItem("levee.error.code"));
    }

    [Fact]
    public async Task A_stream_that_ends_before_the_event_its_vendor_ends_one_with_was_cut_off()
    {
        _transport.Then((_, _) => Task.FromResult(EventStream("event: delta\ndata: {\"text\":\"hi\"}\n\n")));

        await using var stream = (await Vendor().MessagesAsync(endsWithEvent: true, Ct)).Value;
        var cut = await Assert.ThrowsAsync<OperationFailedException>(() => All(stream, Ct));

        Assert.Equal((ErrorKind.Unavailable, LeveeErrors.ProviderUnavailable), (cut.Error.Kind, cut.Error.Code));
    }

    [Fact]
    public async Task A_stream_that_breaks_after_its_first_event_fails_its_reader_as_unavailable_and_is_never_sent_again()
    {
        using var traced = Traced.Start();
        var body = new Gated();
        _transport.Then((_, _) => Task.FromResult(EventStream(body)));
        body.Write("data: {\"text\":\"a\"}\n\n");
        body.Fail(new IOException("reset"));

        await using var stream = (await Vendor().ChatAsync(Ct)).Value;
        var seen = new List<string>();
        var broke = await Assert.ThrowsAsync<OperationFailedException>(async () =>
        {
            await foreach (var delta in stream.WithCancellation(Ct))
            {
                seen.Add(delta.Text);
            }
        });

        Assert.Equal(["a"], seen);
        Assert.Equal(LeveeErrors.ProviderUnavailable, broke.Error.Code);
        Assert.Null(broke.InnerException);
        Assert.Equal(LeveeErrors.ProviderUnavailable, Assert.Single(traced.Spans, s => s.DisplayName == "vendor chat").GetTagItem("levee.error.code"));
        Assert.Single(_transport.Sent);
    }

    [Fact]
    public async Task A_stream_whose_first_bytes_arrived_is_never_sent_again_whatever_fails_after_them()
    {
        _transport.Then((_, _) => Task.FromResult(EventStream("data: {\"text\":\"a\"}\n\n"))).Then((_, _) => Task.FromResult(EventStream("data: {\"text\":\"b\"}\n\n")));

        var broke = await Vendor(o => o.Retries = 2, client: c => c.AddHttpMessageHandler(() => new BreaksAfterTheWire())).ChatAsync(Ct);

        Assert.Equal(LeveeErrors.ProviderUnavailable, broke.Error?.Code);
        Assert.Single(_transport.Sent);
    }

    [Fact]
    public async Task A_stream_whose_first_bytes_arrived_is_never_handed_to_the_wire_again_by_a_handler_of_the_apps()
    {
        _transport.Then((_, _) => Task.FromResult(EventStream("data: {\"text\":\"a\"}\n\n"))).Then((_, _) => Task.FromResult(EventStream("data: {\"text\":\"b\"}\n\n")));

        var again = await Assert.ThrowsAsync<InvalidOperationException>(() => Vendor(client: c => c.AddHttpMessageHandler(() => new SendsTwice())).ChatAsync(Ct));

        Assert.StartsWith("vendor chat's answer is streamed, and was sent to the vendor again after its first bytes arrived", again.Message, StringComparison.Ordinal);
        Assert.Single(_transport.Sent);
    }

    [Fact]
    public async Task A_stream_whose_first_bytes_arrived_read_as_its_credential_refused_is_never_had_again_and_sent()
    {
        _transport.Then((_, _) => Task.FromResult(EventStream("data: {\"text\":\"a\"}\n\n", HttpStatusCode.Accepted)))
            .Then((_, _) => Task.FromResult(EventStream("data: {\"text\":\"b\"}\n\n", HttpStatusCode.Accepted)));
        var had = 0;

        var refused = await Vendor().ExchangedChatAsync((_, _) =>
        {
            had++;
            return Task.FromResult(Result<ProviderCredential>.Success(ProviderCredential.Bearer("conn-acme", $"token-{had}")));
        }, Ct);

        Assert.Equal(LeveeErrors.ProviderCredentialRefused, refused.Error?.Code);
        Assert.Equal(1, had);
        Assert.Single(_transport.Sent);
    }

    /// <summary>A handler of the app's that sends an attempt once more, whatever the first was answered.</summary>
    private sealed class SendsTwice : DelegatingHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            (await base.SendAsync(request, cancellationToken)).Dispose();
            return await base.SendAsync(request, cancellationToken);
        }
    }

    /// <summary>A handler of the app's whose own read of an answer fails after the wire answered it.</summary>
    private sealed class BreaksAfterTheWire : DelegatingHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            using var answered = await base.SendAsync(request, cancellationToken);
            throw new IOException("the handler's own read broke");
        }
    }

    [Theory]
    [InlineData("error", LeveeErrors.ProviderUnavailable)]
    [InlineData("other", LeveeErrors.ProviderUnexpectedResponse)]
    [InlineData("refusal", "chat.refused")]
    public async Task An_event_its_read_refuses_ends_the_stream_and_its_call_with_the_reads_error(string name, string code)
    {
        using var traced = Traced.Start();
        _transport.Then((_, _) => Task.FromResult(EventStream($"event: delta\ndata: {{\"text\":\"a\"}}\n\nevent: {name}\ndata: {{}}\n\nevent: delta\ndata: {{\"text\":\"b\"}}\n\n")));

        await using var stream = (await Vendor().MessagesAsync(endsWithEvent: false, Ct)).Value;
        var refused = await Assert.ThrowsAsync<OperationFailedException>(() => All(stream, Ct));

        Assert.Equal(code, refused.Error.Code);
        Assert.Equal(code, Assert.Single(traced.Spans, s => s.DisplayName == "vendor messages").GetTagItem("levee.error.code"));
    }

    [Fact]
    public async Task An_event_its_record_wont_read_is_unexpected_and_logged_by_its_record_alone()
    {
        _transport.Then((_, _) => Task.FromResult(EventStream("data: {\"secret_word\":\"swordfish\"}\n\n")));

        await using var stream = (await Vendor().ChatAsync(Ct)).Value;
        var refused = await Assert.ThrowsAsync<OperationFailedException>(() => All(stream, Ct));

        Assert.Equal(LeveeErrors.ProviderUnexpectedResponse, refused.Error.Code);
        Assert.Contains(_logs.Written, l => l.Contains("isn't its Delta", StringComparison.Ordinal));
        Assert.DoesNotContain(_logs.Written, l => l.Contains("swordfish", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_read_that_throws_is_its_bug_its_call_ending_internal()
    {
        using var traced = Traced.Start();
        _transport.Then((_, _) => Task.FromResult(EventStream("event: throws\ndata: {}\n\n")));

        await using var stream = (await Vendor().MessagesAsync(endsWithEvent: false, Ct)).Value;
        await Assert.ThrowsAsync<InvalidOperationException>(() => All(stream, Ct));

        Assert.Equal(LeveeErrors.Internal, Assert.Single(traced.Spans, s => s.DisplayName == "vendor messages").GetTagItem("levee.error.code"));
    }

    [Fact]
    public async Task A_stream_that_goes_quiet_past_its_idle_timeout_is_unavailable_and_one_kept_alive_isnt()
    {
        using var traced = Traced.Start();
        var quiet = new Gated();
        quiet.Write("data: {\"text\":\"a\"}\n\n");
        var alive = new Gated();
        alive.Write("data: {\"text\":\"a\"}\n\n");
        _transport.Then((_, _) => Task.FromResult(EventStream(quiet))).Then((_, _) => Task.FromResult(EventStream(alive)));
        var clock = new FakeTimeProvider();
        var vendor = Vendor(o => o.StreamIdleTimeout = Idle, more: s => s.AddSingleton<TimeProvider>(clock));

        await using (var stream = (await vendor.ChatAsync(Ct)).Value)
        {
            var events = stream.GetAsyncEnumerator(Ct);
            Assert.True(await events.MoveNextAsync());
            var next = events.MoveNextAsync().AsTask();
            clock.Advance(Idle);
            var idle = await Assert.ThrowsAsync<OperationFailedException>(() => next);
            Assert.Equal(LeveeErrors.ProviderUnavailable, idle.Error.Code);
            await events.DisposeAsync();
        }
        await using (var stream = (await vendor.ChatAsync(Ct)).Value)
        {
            var events = stream.GetAsyncEnumerator(Ct);
            Assert.True(await events.MoveNextAsync());
            var next = events.MoveNextAsync().AsTask();
            // Twice the idle timeout in all, a keep-alive well within each, each read before the clock moves on.
            for (var i = 0; i < 5; i++)
            {
                clock.Advance(Idle * 0.4);
                alive.Write(": keep-alive\n\n");
                await Until(() => stream.Heard == clock.GetTimestamp());
            }
            alive.Write("data: {\"text\":\"b\"}\n\n");
            alive.End();
            Assert.True(await next);
            Assert.Equal("b", events.Current.Text);
            Assert.False(await events.MoveNextAsync());
            await events.DisposeAsync();
        }

        Assert.Equal([LeveeErrors.ProviderUnavailable, null], traced.Spans.Where(s => s.DisplayName == "vendor chat").Select(s => (string?)s.GetTagItem("levee.error.code")));
        Assert.True(quiet.Disposed && alive.Disposed);
    }

    [Fact]
    public async Task A_stream_nobody_reads_is_let_go_of_after_its_idle_timeout()
    {
        using var traced = Traced.Start();
        var body = new Gated();
        body.Write("data: {\"text\":\"a\"}\n\n");
        _transport.Then((_, _) => Task.FromResult(EventStream(body)));

        var clock = new FakeTimeProvider();
        var stream = (await Vendor(o => o.StreamIdleTimeout = Idle, more: s => s.AddSingleton<TimeProvider>(clock)).ChatAsync(Ct)).Value;
        clock.Advance(Idle);
        await Until(() => body.Disposed);

        Assert.True(body.Disposed);
        Assert.Equal(LeveeErrors.ProviderUnavailable, Assert.Single(traced.Spans, s => s.DisplayName == "vendor chat").GetTagItem("levee.error.code"));
        var late = await Assert.ThrowsAsync<OperationFailedException>(() => All(stream, Ct));
        Assert.Equal(LeveeErrors.ProviderUnavailable, late.Error.Code);
    }

    [Fact]
    public async Task A_stream_let_go_of_while_a_read_waits_wakes_the_read_and_ends_its_call_once()
    {
        using var traced = Traced.Start();
        var body = new Gated();
        body.Write("data: {\"text\":\"a\"}\n\n");
        _transport.Then((_, _) => Task.FromResult(EventStream(body)));

        var stream = (await Vendor().ChatAsync(Ct)).Value;
        var events = stream.GetAsyncEnumerator(Ct);
        Assert.True(await events.MoveNextAsync());
        var waiting = events.MoveNextAsync().AsTask();
        await Task.Delay(50, Ct);
        await stream.DisposeAsync();

        Assert.Equal(LeveeErrors.ProviderUnavailable, (await Assert.ThrowsAsync<OperationFailedException>(() => waiting)).Error.Code);
        await events.DisposeAsync();
        Assert.Null(Assert.Single(traced.Spans, s => s.DisplayName == "vendor chat").GetTagItem("levee.error.code"));
        Assert.True(body.Disposed);
    }

    [Fact]
    public async Task A_stream_its_reader_cancels_before_or_while_reading_ends_cancelled()
    {
        using var traced = Traced.Start();
        var before = new Gated();
        before.Write("data: {\"text\":\"a\"}\n\n");
        var during = new Gated();
        during.Write("data: {\"text\":\"a\"}\n\n");
        _transport.Then((_, _) => Task.FromResult(EventStream(before))).Then((_, _) => Task.FromResult(EventStream(during)));
        var vendor = Vendor();

        using (var cancelled = new CancellationTokenSource())
        {
            await cancelled.CancelAsync();
            await using var stream = (await vendor.ChatAsync(Ct)).Value;
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => All(stream, cancelled.Token));
        }
        using (var stop = new CancellationTokenSource())
        {
            // Cancelled through the send's token too, past the send that returned it.
            await using var stream = (await vendor.ChatAsync(stop.Token)).Value;
            var reading = All(stream, Ct);
            await Task.Delay(50, Ct);
            await stop.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => reading);
        }

        Assert.Equal([LeveeErrors.Cancelled, LeveeErrors.Cancelled], traced.Spans.Where(s => s.DisplayName == "vendor chat").Select(s => (string?)s.GetTagItem("levee.error.code")));
        Assert.True(before.Disposed && during.Disposed);
    }

    [Fact]
    public async Task A_stream_a_handler_buffered_whole_still_ends_with_its_last_events_refusal()
    {
        using var traced = Traced.Start();
        _transport.Then((_, _) => Task.FromResult(EventStream("data: {\"text\":\"a\"}\n\ndata: not json\n\n")));

        await using var stream = (await Vendor(client: c => c.AddHttpMessageHandler(() => new Buffers())).ChatAsync(Ct)).Value;
        var refused = await Assert.ThrowsAsync<OperationFailedException>(() => All(stream, Ct));

        Assert.Equal(LeveeErrors.ProviderUnexpectedResponse, refused.Error.Code);
        Assert.Equal(LeveeErrors.ProviderUnexpectedResponse, Assert.Single(traced.Spans, s => s.DisplayName == "vendor chat").GetTagItem("levee.error.code"));
    }

    [Fact]
    public async Task A_stream_its_read_opens_and_answers_otherwise_is_its_bug_and_let_go_of_with_the_send()
    {
        using var traced = Traced.Start();
        var body = new Gated();
        body.Write("data: {\"text\":\"a\"}\n\n");
        _transport.Then((_, _) => Task.FromResult(EventStream(body)));

        var dropped = await Assert.ThrowsAsync<InvalidOperationException>(() => Vendor().DroppedAsync(Ct));

        Assert.StartsWith("vendor chat.dropped's read opened its answer's events and answered something else", dropped.Message, StringComparison.Ordinal);
        Assert.True(body.Disposed);
        Assert.Equal(LeveeErrors.Internal, Assert.Single(traced.Spans, s => s.DisplayName == "vendor chat.dropped").GetTagItem("levee.error.code"));
    }

    [Fact]
    public async Task A_2xx_that_isnt_events_is_unexpected_and_a_whole_sends_answer_isnt_opened()
    {
        _transport.Then(HttpStatusCode.OK, """{"text":"a"}""").Then(HttpStatusCode.OK, """{"text":"a"}""");
        var vendor = Vendor();

        var json = await vendor.ChatAsync(Ct);
        await Assert.ThrowsAsync<InvalidOperationException>(() => vendor.WholeChatAsync(Ct));

        Assert.Equal(LeveeErrors.ProviderUnexpectedResponse, json.Error?.Code);
    }

    [Fact]
    public async Task A_stream_is_read_to_its_cap_and_no_further_and_its_refusal_only_to_an_answers()
    {
        var exact = "data: {\"text\":\"" + new string('x', 1024 - 19) + "\"}\n\n";
        Assert.Equal(1024, Encoding.UTF8.GetByteCount(exact));
        var over = new Gated();
        over.Write(exact);
        _transport.Then((_, _) => Task.FromResult(EventStream(exact)))
            .Then((_, _) => Task.FromResult(EventStream(over)))
            .Then(HttpStatusCode.UnprocessableEntity, $$"""{"message":"{{new string('x', 2048)}}"}""");
        var capped = Vendor(o => o.MaxStreamBytes = 1024);

        await using var whole = (await capped.ChatAsync(Ct)).Value;
        Assert.Single(await All(whole, Ct));
        await using var past = (await capped.ChatAsync(Ct)).Value;
        over.Write("\n");
        var beyond = await Assert.ThrowsAsync<OperationFailedException>(() => All(past, Ct));
        var refusal = await Vendor(o =>
        {
            o.MaxStreamBytes = 64 * 1024;
            o.MaxAnswerBytes = 1024;
        }).ChatAsync(Ct);

        Assert.Equal(LeveeErrors.ProviderUnexpectedResponse, beyond.Error.Code);
        Assert.Contains("over 1024 bytes", refusal.Error?.Message, StringComparison.Ordinal);
        Assert.Contains("(ProviderOptions.MaxAnswerBytes)", refusal.Error?.Message, StringComparison.Ordinal);
        Assert.Contains("raise MaxStreamBytes where its ProviderOptions are set (to at most 1 GiB)", beyond.Error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_stream_outlives_its_calls_total_timeout_and_its_first_byte_is_held_to_its_attempts()
    {
        var stalled = new Gated();
        var body = new Gated();
        body.Write("data: {\"text\":\"a\"}\n\n");
        _transport.Then((_, _) => Task.FromResult(EventStream(stalled))).Then((_, _) => Task.FromResult(EventStream(body)));
        var vendor = Vendor(o =>
        {
            o.AttemptTimeout = TimeSpan.FromMilliseconds(300);
            o.TotalTimeout = TimeSpan.FromSeconds(1);
        });

        await using var stream = (await vendor.ChatAsync(Ct)).Value;
        var reading = All(stream, Ct);
        for (var i = 0; i < 8; i++)
        {
            await Task.Delay(250, Ct);
            body.Write("data: {\"text\":\"b\"}\n\n");
        }
        body.End();

        Assert.Equal(9, (await reading).Count);
        Assert.Equal(2, _transport.Sent.Count);
        Assert.True(stalled.Disposed);
    }

    [Fact]
    public async Task A_billed_stream_that_breaks_after_its_answer_keeps_the_vendors_answer_on_its_record()
    {
        using var traced = Traced.Start();
        var ledger = new Ledger(_transport);
        var body = new Gated();
        body.Write("data: {\"text\":\"a\"}\n\n");
        body.Fail(new IOException("reset"));
        _transport.Then((_, _) => Task.FromResult(EventStream(body)));

        await using var stream = (await Charging(() => Vendor(more: s => s.AddSingleton<IBilledSendLedger>(ledger)).BilledChatAsync(Ct))).Value;
        await Assert.ThrowsAsync<OperationFailedException>(() => All(stream, Ct));

        Assert.Equal(new BilledSendEnd(BilledOutcome.Answered, 200, null, MayHaveReached: true, Attempts: 1), Assert.Single(ledger.Ended).End);
        var span = Assert.Single(traced.Spans, s => s.DisplayName == "vendor chat.billed");
        Assert.Equal(LeveeErrors.ProviderUnavailable, span.GetTagItem("levee.error.code"));
        Assert.Single(span.Events, e => e.Name == "levee.provider.attempt");
    }

    [Fact]
    public async Task An_action_done_once_is_never_streamed_since_no_read_of_whether_it_landed_can_answer_a_stream()
    {
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => Charging(() => Vendor().OnceChatAsync("k1", Ct)));

        Assert.Contains("vendor chat.once", refused.Message, StringComparison.Ordinal);
        Assert.Empty(_transport.Sent);
    }

    [Fact]
    public async Task A_stream_is_read_once()
    {
        _transport.Then((_, _) => Task.FromResult(EventStream("data: {\"text\":\"a\"}\n\n")));

        await using var stream = (await Vendor().ChatAsync(Ct)).Value;
        await All(stream, Ct);

        Assert.Throws<InvalidOperationException>(() => stream.GetAsyncEnumerator(Ct));
    }
}
