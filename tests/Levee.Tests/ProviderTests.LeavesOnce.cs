using System.Net;
using System.Text;
using Levee.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http;
using Microsoft.Extensions.Time.Testing;

namespace Levee.Tests;

/// <summary>
/// Whether an attempt may go on the wire is decided once, at the transport's edge, from what the call itself holds: its
/// attempt, its end, its cancellation, its time and its stream's opening. No handler gets around it: one wrapping the
/// transport, one put before Levee's retries, one that drops its token or sends late, or one that sends synchronously.
/// </summary>
public sealed partial class ProviderTests
{
    private const string Quoted = """{"part_number":"p","price":2}""";

    [Fact]
    public async Task A_stream_a_wrapper_of_the_primary_sends_again_once_its_first_bytes_arrived_is_refused_at_the_wire()
    {
        _transport.Then((_, _) => Task.FromResult(EventStream("data: {\"text\":\"a\"}\n\n"))).Then((_, _) => Task.FromResult(EventStream("data: {\"text\":\"b\"}\n\n")));

        var again = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Vendor(client: c => c.ConfigurePrimaryHttpMessageHandler(() => new SendsTwice { InnerHandler = _transport })).ChatAsync(Ct));

        Assert.StartsWith("vendor chat's answer is streamed, and was sent to the vendor again after its first bytes arrived", again.Message, StringComparison.Ordinal);
        Assert.Single(_transport.Sent);
    }

    [Fact]
    public async Task An_attempt_a_handler_holds_past_its_calls_timeout_and_sends_with_no_token_never_reaches_the_wire()
    {
        var clock = new FakeTimeProvider();
        _transport.Then(HttpStatusCode.OK, Quoted);

        var late = await Vendor(o => o.Retries = 0, client: c => c.AddHttpMessageHandler(() => new HoldsPast(clock, TimeSpan.FromSeconds(31))),
            more: s => s.AddSingleton<TimeProvider>(clock)).LookupAsync("p", Ct);

        Assert.Equal(LeveeErrors.ProviderUnavailable, late.Error?.Code);
        Assert.Empty(_transport.Sent);
    }

    [Fact]
    public async Task An_attempt_a_handler_sends_again_after_its_attempt_ended_never_reaches_the_wire()
    {
        var gate = new TaskCompletionSource();
        var later = new SendsLater(gate.Task);
        _transport.Then(HttpStatusCode.OK, Quoted).Then(HttpStatusCode.OK, Quoted);

        var quote = await Vendor(o => o.Retries = 0, client: c => c.AddHttpMessageHandler(() => later)).LookupAsync("p", Ct);
        gate.SetResult();
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => later.Late!);

        Assert.True(quote.IsSuccess);
        Assert.StartsWith("vendor lookup was handed to the wire by a handler of the provider's after its attempt ended", refused.Message, StringComparison.Ordinal);
        Assert.Single(_transport.Sent);
    }

    [Fact]
    public async Task A_send_a_handler_before_levees_retries_hands_over_twice_reaches_the_wire_once()
    {
        _transport.Then(HttpStatusCode.OK, Quoted).Then(HttpStatusCode.OK, Quoted);

        var twice = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Vendor(o => o.Retries = 0, more: s => s.AddSingleton<IHttpMessageHandlerBuilderFilter>(new Prepends(() => new SendsTwice()))).LookupAsync("p", Ct));

        Assert.StartsWith("vendor lookup was handed to Levee's retries twice", twice.Message, StringComparison.Ordinal);
        Assert.Single(_transport.Sent);
    }

    /// <param name="entered">Whether the handler's forward reached Levee's retries before the call ended, and waits inside them.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_send_a_handler_before_levees_retries_forwards_after_its_call_ended_never_reaches_the_wire(bool entered)
    {
        var gate = new TaskCompletionSource();
        var cached = new AnswersThenForwards(entered ? Task.CompletedTask : gate.Task);
        _transport.Then(HttpStatusCode.OK, Quoted);

        var quote = await Vendor(o => o.Retries = 0, client: c => c.AddHttpMessageHandler(() => new Waits(entered ? gate.Task : Task.CompletedTask)),
            more: s => s.AddSingleton<IHttpMessageHandlerBuilderFilter>(new Prepends(() => cached))).LookupAsync("p", Ct);
        gate.SetResult();
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => cached.Late!);

        Assert.True(quote.IsSuccess);
        Assert.StartsWith("vendor lookup was handed to the wire by a handler of the provider's after its attempt ended", refused.Message, StringComparison.Ordinal);
        Assert.Empty(_transport.Sent);
    }

    /// <param name="wrapsThePrimary">Whether the handler wraps the transport, past Levee's edge, or is one of the provider's own.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_handler_that_sends_synchronously_is_refused_before_the_wire(bool wrapsThePrimary)
    {
        var sync = new SynchronousTransport();

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => Vendor(client: c =>
        {
            if (wrapsThePrimary)
            {
                c.ConfigurePrimaryHttpMessageHandler(() => new SendsSynchronously { InnerHandler = sync });
            }
            else
            {
                c.ConfigurePrimaryHttpMessageHandler(() => sync).AddHttpMessageHandler(() => new SendsSynchronously());
            }
        }).LookupAsync("p", Ct));

        Assert.StartsWith("vendor lookup was sent synchronously through the provider's handlers", refused.Message, StringComparison.Ordinal);
        Assert.Equal(0, sync.Sent);
    }

    [Fact]
    public async Task A_refusal_a_handler_made_of_the_vendors_answer_has_no_credential_had_again_and_sends_nothing_more()
    {
        var ledger = new Ledger(_transport);
        _transport.Then(HttpStatusCode.OK, Quoted).Then(HttpStatusCode.OK, Quoted);
        var vendor = Vendor(more: s => s.AddSingleton<IBilledSendLedger>(ledger).AddSingleton<IHttpMessageHandlerBuilderFilter>(new Prepends(() => new Refuses())));
        var had = 0;

        var refused = await Charging(() => vendor.PriceExchangedAsync((_, _) =>
        {
            had++;
            return Task.FromResult(Result<ProviderCredential>.Success(ProviderCredential.Bearer("conn-acme", $"token-{had}")));
        }, Ct));

        Assert.Equal(LeveeErrors.ProviderCredentialRefused, refused.Error?.Code);
        Assert.Equal(1, had);
        Assert.Single(_transport.Sent);
        Assert.Single(ledger.Started);
    }

    [Fact]
    public async Task An_sdk_call_whose_timeout_ran_out_before_its_send_never_reaches_the_wire_though_no_timer_fired()
    {
        var clock = new FakeTimeProvider();
        _transport.Then(HttpStatusCode.OK, PayCharged);
        var pay = Sdk<PayApi>("https://pay.vendor.test/v1/", s => s.AddSingleton<TimeProvider>(new HeldTimers(clock))
                .AddSingleton(p => new PaySdk(p.GetRequiredService<ProviderClient<PayApi>>().Transport())),
            o => (o.Retries, o.TotalTimeout, o.AttemptTimeout) = (0, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(5)))
            .GetRequiredService<PayApi>();

        var late = await pay.ReadAsync(new AdvancingUpload(clock, TimeSpan.FromSeconds(6)), Ct);

        Assert.Equal(LeveeErrors.ProviderUnavailable, late.Error?.Code);
        Assert.Empty(_transport.Sent);
    }

    [Fact]
    public async Task An_sdk_calls_cancellation_stops_its_request_whatever_token_the_sdk_passes()
    {
        var entered = new TaskCompletionSource();
        _transport.Then(async (_, ct) =>
        {
            entered.SetResult();
            await Task.Delay(Timeout.Infinite, ct);
            throw new InvalidOperationException("unreachable");
        });
        var pay = Pay(options: o => (o.TotalTimeout, o.AttemptTimeout) = (TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(30)));
        var deaf = new DeafSdk(PayTransport(pay));
        using var before = new CancellationTokenSource();
        await before.CancelAsync();
        using var waiting = CancellationTokenSource.CreateLinkedTokenSource(Ct);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pay.DeafAsync(deaf, before.Token));
        Assert.Empty(_transport.Sent);
        var sent = pay.DeafAsync(deaf, waiting.Token);
        await entered.Task.WaitAsync(Ct);
        await waiting.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => sent.WaitAsync(TimeSpan.FromSeconds(10), Ct));
    }

    [Fact]
    public async Task An_sdk_request_still_on_its_way_as_its_action_returns_never_reaches_the_wire()
    {
        var gate = new TaskCompletionSource();
        _transport.Then(HttpStatusCode.OK, """{"balance":1}""");
        var pay = Sdk<PayApi>("https://pay.vendor.test/v1/", s => s.AddSingleton(p => new PaySdk(p.GetRequiredService<ProviderClient<PayApi>>().Transport())),
            ledger: new GatedLedger(new Ledger(_transport), gate.Task)).GetRequiredService<PayApi>();

        var left = await pay.DeafLaterAsync(new DeafSdk(PayTransport(pay)), Ct);
        gate.SetResult();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => left.Value);
        Assert.Empty(_transport.Sent);
    }

    [Fact]
    public async Task An_sdk_request_a_handler_left_at_the_wire_as_it_answered_early_is_cancelled_as_its_action_returns()
    {
        var entered = new TaskCompletionSource();
        var cancelled = new TaskCompletionSource();
        _transport.Then(async (_, ct) =>
        {
            entered.SetResult();
            // Told by the wait ending under its token, not by a registration on it: one disposed as the wait ends is dropped
            // unrun while the cancelling thread is still running the token's callbacks.
            try
            {
                await Task.Delay(Timeout.Infinite, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                cancelled.SetResult();
                throw;
            }
            throw new InvalidOperationException("unreachable");
        });
        var early = new AnswersEarly(entered.Task);
        var pay = Sdk<PayApi>("https://pay.vendor.test/v1/", s => s.AddSingleton(p => new PaySdk(p.GetRequiredService<ProviderClient<PayApi>>().Transport())),
            o => (o.Retries, o.TotalTimeout, o.AttemptTimeout) = (0, TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(1)), client: c => c.AddHttpMessageHandler(() => early))
            .GetRequiredService<PayApi>();

        var answered = await pay.DeafAsync(new DeafSdk(PayTransport(pay)), Ct);
        await cancelled.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);

        Assert.True(answered.IsSuccess);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => early.Forward!);
    }

    [Fact]
    public async Task An_attempt_whose_own_timeout_ran_out_before_the_wire_though_no_timer_fired_is_tried_again()
    {
        var clock = new FakeTimeProvider();
        _transport.Then(HttpStatusCode.OK, Quoted);
        var stalls = 1;

        var quote = await Vendor(o => (o.Retries, o.AttemptTimeout) = (1, TimeSpan.FromSeconds(5)),
            client: c => c.AddHttpMessageHandler(() => new Advances(() =>
            {
                if (stalls-- > 0)
                {
                    clock.Advance(TimeSpan.FromSeconds(6));
                }
            })),
            more: s => s.AddSingleton<TimeProvider>(new HeldTimers(clock))).LookupAsync("p", Ct);

        Assert.True(quote.IsSuccess);
        Assert.Single(_transport.Sent);
    }

    [Fact]
    public async Task An_sdk_is_handed_an_answer_that_keeps_the_request_it_made()
    {
        _transport.Then(HttpStatusCode.OK, """{"balance":1}""");
        var pay = Pay();

        var kept = await pay.KeptAsync(new KeepsRequestSdk(PayTransport(pay)), Ct);

        Assert.True(kept.Value);
    }

    private static HttpClient PayTransport(PayApi pay) => pay.Client.Transport();

    /// <summary>A handler that lets its attempt's time run out, then sends it with no token of its own.</summary>
    private sealed class HoldsPast(FakeTimeProvider clock, TimeSpan by) : DelegatingHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            clock.Advance(by);
            return base.SendAsync(request, CancellationToken.None);
        }
    }

    /// <summary>A handler that, once its attempt is answered, sends it once more when its gate opens: a send it didn't await.</summary>
    private sealed class SendsLater(Task gate) : DelegatingHandler
    {
        public Task? Late { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var response = await base.SendAsync(request, cancellationToken);
            Late = AgainAsync(request);
            return response;
        }

        private async Task AgainAsync(HttpRequestMessage request)
        {
            await gate;
            (await base.SendAsync(request, CancellationToken.None)).Dispose();
        }
    }

    /// <summary>A handler that forwards its attempt and, once the transport has it, answers from its cache without waiting for the wire.</summary>
    private sealed class AnswersEarly(Task entered) : DelegatingHandler
    {
        public Task? Forward { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Forward = base.SendAsync(request, CancellationToken.None);
            await entered;
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{\"balance\":1}", Encoding.UTF8, "application/json") };
        }
    }

    /// <summary>A handler that lets the clock run before handing each attempt on.</summary>
    private sealed class Advances(Action advance) : DelegatingHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            advance();
            return base.SendAsync(request, cancellationToken);
        }
    }

    /// <summary>A handler before Levee's retries that answers from its cache, and forwards the request once its gate opens.</summary>
    private sealed class AnswersThenForwards(Task gate) : DelegatingHandler
    {
        public Task? Late { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Late = ForwardAsync(request);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Quoted, Encoding.UTF8, "application/json") });
        }

        private async Task ForwardAsync(HttpRequestMessage request)
        {
            await gate;
            (await base.SendAsync(request, CancellationToken.None)).Dispose();
        }
    }

    /// <summary>A handler of the provider's that waits for its gate before handing the attempt on.</summary>
    private sealed class Waits(Task gate) : DelegatingHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            await gate;
            return await base.SendAsync(request, cancellationToken);
        }
    }

    /// <summary>A handler that answers every 2xx as a 401, as a handler that judges the vendor's answer itself might.</summary>
    private sealed class Refuses : DelegatingHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var response = await base.SendAsync(request, cancellationToken);
            response.StatusCode = HttpStatusCode.Unauthorized;
            return response;
        }
    }

    private sealed class SendsSynchronously : DelegatingHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(Send(request, cancellationToken));
    }

    /// <summary>A transport that sends synchronously as well, counting each.</summary>
    private sealed class SynchronousTransport : HttpMessageHandler
    {
        private int _sent;

        public int Sent => _sent;

        protected override HttpResponseMessage Send(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _sent);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Quoted, Encoding.UTF8, "application/json") };
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(Send(request, cancellationToken));
    }

    /// <summary>A filter after Levee's that puts a handler before its retries.</summary>
    private sealed class Prepends(Func<DelegatingHandler> handler) : IHttpMessageHandlerBuilderFilter
    {
        public Action<HttpMessageHandlerBuilder> Configure(Action<HttpMessageHandlerBuilder> next) => builder =>
        {
            next(builder);
            builder.AdditionalHandlers.Insert(0, handler());
        };
    }

    /// <summary>A clock whose time moves while none of its timers fires, as on a machine too loaded to run them yet.</summary>
    private sealed class HeldTimers(FakeTimeProvider clock) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => clock.GetUtcNow();

        public override long GetTimestamp() => clock.GetTimestamp();

        public override long TimestampFrequency => clock.TimestampFrequency;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) => new Held();

        private sealed class Held : ITimer
        {
            public bool Change(TimeSpan dueTime, TimeSpan period) => true;

            public void Dispose()
            {
            }

            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }

    /// <summary>An upload that takes <c>by</c> of the clock's time to hand over.</summary>
    private sealed class AdvancingUpload(FakeTimeProvider clock, TimeSpan by) : HttpContent
    {
        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context)
        {
            clock.Advance(by);
            await stream.WriteAsync(Encoding.UTF8.GetBytes("{\"amount\":1}"));
        }

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }

    /// <summary>A ledger whose record is kept only once its gate opens.</summary>
    private sealed class GatedLedger(Ledger ledger, Task gate) : IBilledSendLedger
    {
        public bool RecordsOutsideOperations => ledger.RecordsOutsideOperations;

        public async Task<Error?> SendingAsync(BilledSendStart send, BilledFor? call, CancellationToken ct)
        {
            await gate;
            return await ledger.SendingAsync(send, call, ct);
        }

        public Task SentAsync(Guid id, BilledSendEnd end, BilledFor? call) => ledger.SentAsync(id, end, call);
    }
}

/// <summary>A vendor's SDK that sends under no token, whatever its caller's.</summary>
internal sealed class DeafSdk(HttpClient http)
{
    public async Task<string> BalanceAsync()
    {
        using var response = await http.GetAsync("https://pay.vendor.test/v1/balance", CancellationToken.None);
        return await response.Content.ReadAsStringAsync(CancellationToken.None);
    }
}

/// <summary>A vendor's SDK that reads the request its answer is to, as some check what they sent.</summary>
internal sealed class KeepsRequestSdk(HttpClient http)
{
    public async Task<bool> KeptAsync(CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "https://pay.vendor.test/v1/balance");
        using var response = await http.SendAsync(request, ct);
        return ReferenceEquals(response.RequestMessage, request);
    }
}
