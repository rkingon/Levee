using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using Levee.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Levee.Tests;

public sealed partial class ProviderTests
{
    [Fact]
    public async Task An_action_that_repeats_safely_is_sent_again_after_a_transient_failure()
    {
        _transport.Then(HttpStatusCode.InternalServerError).Throws(new HttpRequestException(HttpRequestError.ResponseEnded))
            .Then((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new BrokenBody() }))
            .Then(HttpStatusCode.OK, """{"part_number":"p","price":2}""");

        var quote = await Vendor().LookupAsync("p", Ct);

        Assert.Equal(2m, quote.Value.Price);
        Assert.Equal(4, _transport.Sent.Count);
    }

    [Fact]
    public async Task An_action_that_keeps_failing_is_unavailable_after_its_retries()
    {
        _transport.Then(HttpStatusCode.BadGateway);

        var quote = await Vendor(o => o.Retries = 2).LookupAsync("p", Ct);

        Assert.Equal((ErrorKind.Unavailable, LeveeErrors.ProviderUnavailable, true), (quote.Error!.Kind, quote.Error.Code, quote.Error.Transient));
        Assert.Equal(3, _transport.Sent.Count);
    }

    /// <summary>The vendor holds every send to the key, so a send again, after whatever failed, is one act there.</summary>
    [Theory]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.BadGateway)]
    [InlineData(HttpStatusCode.GatewayTimeout)]
    public async Task A_keyed_action_is_sent_again_with_its_one_key_after_a_5xx(HttpStatusCode status)
    {
        _transport.Then(status).Then(HttpStatusCode.OK, """{"id":"o-1","email":"ada@example.com","eta":null}""");

        var order = await Charging(() => Vendor().OrderAsync(Ordered, "k1", Ct));

        Assert.Equal("o-1", order.Value.Id);
        Assert.Equal(["k1", "k1"], _transport.Sent.Select(s => s.Key));
    }

    [Fact]
    public async Task A_keyed_action_whose_answer_broke_off_after_the_vendor_answered_is_sent_again_with_its_key()
    {
        _transport.Then((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.Created)
        {
            Content = new BrokenBody(new HttpRequestException(HttpRequestError.ConnectionError)),
        })).Throws(new HttpRequestException(HttpRequestError.ResponseEnded)).Then(HttpStatusCode.OK, """{"id":"o-1","email":"ada@example.com","eta":null}""");

        var order = await Charging(() => Vendor().OrderAsync(Ordered, "k1", Ct));

        Assert.Equal("o-1", order.Value.Id);
        Assert.Equal(["k1", "k1", "k1"], _transport.Sent.Select(s => s.Key));
    }

    [Theory]
    [InlineData(HttpRequestError.ConnectionError)]
    [InlineData(HttpRequestError.NameResolutionError)]
    [InlineData(HttpRequestError.SecureConnectionError)]
    public async Task A_vendor_never_reached_is_unavailable_after_its_retries(HttpRequestError error)
    {
        _transport.Throws(new HttpRequestException(error));

        var order = await Charging(() => Vendor(o => o.Retries = 1).OrderAsync(Ordered, "k1", Ct));

        Assert.Equal((LeveeErrors.ProviderUnavailable, true), (order.Error!.Code, order.Error.Transient));
        Assert.Equal(2, _transport.Sent.Count);
    }

    /// <summary>The authentication handler fails before the wire: nothing left, and trying again is what can help.</summary>
    [Fact]
    public async Task A_handler_of_the_providers_that_fails_before_anything_left_is_unavailable_not_a_vendors_answer()
    {
        var order = await Charging(() => Vendor(o => o.Retries = 0, client: c => c.AddHttpMessageHandler(() => new KeyUnreadable())).OrderAsync(Ordered, "k1", Ct));

        Assert.Equal((ErrorKind.Unavailable, LeveeErrors.ProviderUnavailable, true), (order.Error!.Kind, order.Error.Code, order.Error.Transient));
        Assert.Empty(_transport.Sent);
    }

    /// <summary>An attempt is told around every handler of the provider's: one its authentication fails is an attempt too.</summary>
    [Fact]
    public async Task Each_attempt_its_authentication_fails_before_the_wire_is_told_as_one()
    {
        var spans = new ConcurrentQueue<Activity>();
        using var listener = new ActivityListener
        {
            ShouldListenTo = s => s.Name == "Levee",
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = spans.Enqueue,
        };
        ActivitySource.AddActivityListener(listener);

        var quote = await Vendor(o => o.Retries = 2, client: c => c.AddHttpMessageHandler(() => new KeyUnreadable())).LookupAsync("p", Ct);

        Assert.Equal(LeveeErrors.ProviderUnavailable, quote.Error!.Code);
        Assert.Empty(_transport.Sent);
        var call = Assert.Single(spans, s => s.DisplayName == "vendor lookup");
        Assert.Equal(3, call.GetTagItem("levee.provider.attempts"));
        Assert.Equal([1, 2, 3], call.Events.Select(e => (int)e.Tags.Single(t => t.Key == "levee.provider.attempt").Value!));
        Assert.Equal(3, _logs.Entries.Count(e => e.Message.Contains("lookup attempt", StringComparison.Ordinal) && e.Message.Contains("failed", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task What_an_answer_is_measured_by_for_its_attempt_never_changes_it_and_an_unknown_length_still_tells_it()
    {
        var spans = new ConcurrentQueue<Activity>();
        using var listener = new ActivityListener
        {
            ShouldListenTo = s => s.Name == "Levee",
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = spans.Enqueue,
        };
        ActivitySource.AddActivityListener(listener);

        var quote = await Vendor(o => o.Retries = 2, client: c => c.AddHttpMessageHandler(() => new Throttles())).LookupAsync("p", Ct);

        Assert.Equal((LeveeErrors.ProviderRateLimited, TimeSpan.FromSeconds(40)), (quote.Error!.Code, quote.Error.RetryAfter));
        Assert.Empty(_transport.Sent);
        var attempt = Assert.Single(Assert.Single(spans, s => s.DisplayName == "vendor lookup").Events);
        Assert.Equal(429, attempt.Tags.Single(t => t.Key == "http.response.status_code").Value);
        Assert.DoesNotContain(attempt.Tags, t => t.Key == "http.response.body.size");
        Assert.Single(_logs.Entries, e => e.Message.Contains("lookup attempt 1 answered 429", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_rate_limit_carries_its_wait_and_isnt_retried()
    {
        _transport.Then(HttpStatusCode.TooManyRequests, with: r => r.Headers.RetryAfter = new(TimeSpan.FromSeconds(30)));

        var quote = await Vendor().LookupAsync("p", Ct);

        Assert.Equal((ErrorKind.Unavailable, LeveeErrors.ProviderRateLimited, TimeSpan.FromSeconds(30)), (quote.Error!.Kind, quote.Error.Code, quote.Error.RetryAfter));
        Assert.Single(_transport.Sent);
    }

    [Fact]
    public async Task A_5xx_that_names_its_wait_is_answered_with_it_for_every_action()
    {
        _transport.Then(HttpStatusCode.ServiceUnavailable, with: r => r.Headers.RetryAfter = new(TimeSpan.FromMinutes(2)));

        var safe = await Vendor().LookupAsync("p", Ct);
        var keyed = await Charging(() => Vendor().OrderAsync(Ordered, "k1", Ct));

        Assert.All([safe.Error!, keyed.Error!], e => Assert.Equal((LeveeErrors.ProviderUnavailable, true, TimeSpan.FromMinutes(2)), (e.Code, e.Transient, e.RetryAfter)));
        Assert.Equal(2, _transport.Sent.Count);
    }

    [Fact]
    public async Task A_408_is_transient()
    {
        _transport.Then(HttpStatusCode.RequestTimeout);

        var order = await Charging(() => Vendor(o => o.Retries = 0).OrderAsync(Ordered, "k1", Ct));

        Assert.Equal((LeveeErrors.ProviderUnavailable, true), (order.Error!.Code, order.Error.Transient));
        Assert.Single(_transport.Sent);
    }

    [Theory]
    [InlineData(HttpStatusCode.TooManyRequests, LeveeErrors.ProviderRateLimited)]
    [InlineData(HttpStatusCode.ServiceUnavailable, LeveeErrors.ProviderUnavailable)]
    public async Task A_refusals_wait_survives_a_body_that_breaks_off_and_isnt_retried_over(HttpStatusCode status, string code)
    {
        _transport.Then((_, _) => Task.FromResult(new HttpResponseMessage(status) { Content = new BrokenBody(), Headers = { RetryAfter = new(TimeSpan.FromSeconds(40)) } }));

        var quote = await Vendor().LookupAsync("p", Ct);

        Assert.Equal((code, TimeSpan.FromSeconds(40)), (quote.Error!.Code, quote.Error.RetryAfter));
        Assert.Single(_transport.Sent);
    }

    [Fact]
    public async Task An_attempt_that_doesnt_answer_in_time_is_retried_for_every_action_a_keyed_one_with_its_key()
    {
        _transport.Hangs();

        var safe = await Vendor(o => (o.AttemptTimeout, o.Retries) = (TimeSpan.FromMilliseconds(50), 2)).LookupAsync("p", Ct);
        var tried = _transport.Sent.Count;
        var keyed = await Charging(() => Vendor(o => (o.AttemptTimeout, o.Retries) = (TimeSpan.FromMilliseconds(50), 2)).OrderAsync(Ordered, "k1", Ct));

        Assert.Equal((LeveeErrors.ProviderUnavailable, 3), (safe.Error!.Code, tried));
        Assert.Equal(LeveeErrors.ProviderUnavailable, keyed.Error!.Code);
        Assert.Equal(["k1", "k1", "k1"], _transport.Sent.Skip(tried).Select(s => s.Key));
    }

    /// <summary>On a clock the test moves: the second attempt starts as the first times out, and the total ends it.</summary>
    [Fact]
    public async Task A_call_is_held_to_its_total_timeout_across_its_retries()
    {
        _transport.Hangs();
        var clock = new Microsoft.Extensions.Time.Testing.FakeTimeProvider();
        var vendor = Vendor(o => (o.TotalTimeout, o.AttemptTimeout, o.Retries) = (TimeSpan.FromSeconds(20), TimeSpan.FromSeconds(15), 10),
            more: s => s.AddSingleton<TimeProvider>(clock));

        var call = vendor.LookupAsync("p", Ct);
        await Sent(1);
        clock.Advance(TimeSpan.FromSeconds(15));
        await Sent(2);
        clock.Advance(TimeSpan.FromSeconds(5));
        var quote = await call;

        Assert.Equal(LeveeErrors.ProviderUnavailable, quote.Error!.Code);
        Assert.Equal(2, _transport.Sent.Count);
    }

    /// <summary>
    /// Five minutes on the clock the provider's pipeline keeps, past <c>HttpClient</c>'s own 100 seconds: the deadline is
    /// <see cref="ProviderOptions.TotalTimeout"/> alone. The client's own timer runs on the wall clock, so it's shown off by
    /// a registration that sets it to 100 milliseconds and a call that outlives them.
    /// </summary>
    [Fact]
    public async Task A_call_is_held_to_its_total_timeout_alone_whatever_the_clients_own_timer_says()
    {
        _transport.Hangs();
        var clock = new Microsoft.Extensions.Time.Testing.FakeTimeProvider();
        var vendor = Vendor(o => (o.TotalTimeout, o.AttemptTimeout, o.Retries) = (TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(5), 0),
            client: b => b.ConfigureHttpClient(http => http.Timeout = TimeSpan.FromMilliseconds(100)), more: s => s.AddSingleton<TimeProvider>(clock));

        var call = vendor.LookupAsync("p", Ct);
        await Sent(1);
        clock.Advance(TimeSpan.FromSeconds(120));
        await Task.Delay(400, Ct);
        Assert.False(call.IsCompleted);
        clock.Advance(TimeSpan.FromMinutes(3));
        var quote = await call;

        Assert.Equal(LeveeErrors.ProviderUnavailable, quote.Error!.Code);
    }

    /// <summary>Until the vendor has had <paramref name="count"/> requests: what a test moving the clock waits for before each move.</summary>
    private async Task Sent(int count)
    {
        while (_transport.Sent.Count < count)
        {
            await Task.Delay(5, Ct);
        }
    }

    [Fact]
    public async Task The_callers_cancellation_is_thrown_never_answered()
    {
        _transport.Hangs();
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        cancel.CancelAfter(TimeSpan.FromMilliseconds(50));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Vendor().LookupAsync("p", cancel.Token));
    }

    [Fact]
    public async Task The_authentication_handler_runs_for_every_attempt()
    {
        _transport.Then(HttpStatusCode.InternalServerError).Then(HttpStatusCode.OK, """{"part_number":"p","price":2}""");

        await Vendor(client: c => c.AddHttpMessageHandler(() => new Auth())).LookupAsync("p", Ct);

        Assert.Equal(["Bearer token-1", "Bearer token-2"], _transport.Sent.Select(s => s.Auth));
    }

    /// <summary>The standard handler retries a 5xx itself, on its own budget: taken out, the call's retries are Levee's alone.</summary>
    [Fact]
    public async Task A_resilience_handler_of_the_apps_own_is_taken_out_so_the_calls_retries_are_its_own()
    {
        _transport.Then(HttpStatusCode.InternalServerError);

        var quote = await Vendor(o => o.Retries = 0, client: c => c.AddStandardResilienceHandler(), more: s => s.ConfigureHttpClientDefaults(d => d.AddStandardResilienceHandler()))
            .LookupAsync("p", Ct);

        Assert.Equal(LeveeErrors.ProviderUnavailable, quote.Error!.Code);
        Assert.Single(_transport.Sent);
    }

    [Theory]
    [InlineData(0, 10_000, 3)]
    [InlineData(30_000, 31_000, 3)]
    [InlineData(30_000, 10_000, -1)]
    public void Timeouts_and_retries_out_of_bounds_are_refused_as_its_registered(int total, int attempt, int retries) =>
        Assert.Throws<InvalidOperationException>(() => new ServiceCollection().AddLeveeProvider<Vendor>(_ => { }, o =>
            (o.TotalTimeout, o.AttemptTimeout, o.Retries) = (TimeSpan.FromMilliseconds(total), TimeSpan.FromMilliseconds(attempt), retries)));

    /// <summary>A retry of the app's own between Levee's handlers sends the same message, its key on it: one act at the vendor.</summary>
    [Fact]
    public async Task A_retry_policy_of_the_apps_between_Levees_handlers_sends_a_keyed_action_again_with_its_key()
    {
        _transport.Then(HttpStatusCode.ServiceUnavailable).Then(HttpStatusCode.OK, """{"id":"o-1","email":"ada@example.com","eta":null}""");

        var order = await Charging(() => Vendor(more: s => s.ConfigureHttpClientDefaults(d => d.AddHttpMessageHandler(() => new Resend()))).OrderAsync(Ordered, "k1", Ct));

        Assert.Equal("o-1", order.Value.Id);
        Assert.Equal(["k1", "k1"], _transport.Sent.Select(s => s.Key));
    }

    [Fact]
    public async Task Each_attempt_is_a_message_of_its_own_so_what_a_handler_adds_doesnt_pile_up()
    {
        _transport.Then(HttpStatusCode.InternalServerError).Then(HttpStatusCode.BadGateway).Then(HttpStatusCode.OK, """{"part_number":"p","price":2}""");

        var quote = await Vendor(client: c => c.AddHttpMessageHandler(() => new ApiKey())).LookupAsync("p", Ct);

        Assert.True(quote.IsSuccess);
        Assert.Equal([1, 1, 1], _transport.ApiKeys);
    }

    [Fact]
    public async Task A_body_is_written_once_so_every_attempt_sends_its_bytes_and_no_getter_runs_again()
    {
        _transport.Then(HttpStatusCode.InternalServerError).Then(HttpStatusCode.NoContent);

        var stamped = await Vendor().StampAsync(new Flaky(), Ct);

        Assert.True(stamped.IsSuccess);
        Assert.Equal(["""{"stamp":"first"}""", """{"stamp":"first"}"""], _transport.Sent.Select(s => s.Body));
    }
}
