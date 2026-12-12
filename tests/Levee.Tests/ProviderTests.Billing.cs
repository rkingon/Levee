using System.Net;
using Levee.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Levee.Tests;

public sealed partial class ProviderTests
{
    /// <summary>Each attempt that may have reached the vendor may have been charged: its failure is the caller's, never sent again within the call.</summary>
    [Fact]
    public async Task A_billed_action_that_may_have_reached_the_vendor_isnt_sent_again_within_its_call()
    {
        var vendor = Vendor(o => (o.AttemptTimeout, o.Retries) = (TimeSpan.FromMilliseconds(50), 3));
        var outcomes = new List<Result<Quote>>();
        foreach (var answer in new Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>[]
        {
            (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadGateway)),
            (_, _) => Task.FromException<HttpResponseMessage>(new HttpRequestException(HttpRequestError.ResponseEnded)),
            (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new BrokenBody(new HttpRequestException(HttpRequestError.ConnectionError)) }),
            async (_, ct) => { await Task.Delay(Timeout.Infinite, ct); return new HttpResponseMessage(HttpStatusCode.OK); },
        })
        {
            _transport.Then(answer);
            outcomes.Add(await vendor.PriceAsync("p", Ct));
        }

        Assert.All(outcomes, o => Assert.Equal((LeveeErrors.ProviderUnavailable, true), (o.Error!.Code, o.Error.Transient)));
        Assert.Equal(4, _transport.Sent.Count);
    }

    [Fact]
    public async Task A_keyed_action_the_vendor_bills_each_request_of_isnt_sent_again_once_it_may_have_reached_it()
    {
        _transport.Then(HttpStatusCode.BadGateway).Then(HttpStatusCode.OK, """{"id":"o-1","email":"ada@example.com","eta":null}""");

        var reserved = await Charging(() => Vendor(more: s => s.AddSingleton<IBilledSendLedger>(new Ledger(_transport))).ReserveAsync(Ordered, "k1", Ct));

        Assert.Equal(LeveeErrors.ProviderUnavailable, reserved.Error!.Code);
        Assert.Equal([KeyIn("acme", "k1")], _transport.Sent.Select(s => s.Key));
    }

    [Fact]
    public async Task A_billed_send_is_recorded_before_it_leaves_and_its_outcome_after_under_one_id_the_vendor_is_sent()
    {
        var ledger = new Ledger(_transport);
        _transport.Then(HttpStatusCode.OK, """{"part_number":"p","price":2}""");

        var quote = await Charging(() => Vendor(more: s => s.AddSingleton<IBilledSendLedger>(ledger)).QuoteAsync("p", Ct));

        Assert.True(quote.IsSuccess);
        var (send, operation, scope, sentBefore) = Assert.Single(ledger.Started);
        Assert.Equal(("vendor", "quote", "probe.charge", "acme", 0), (send.Provider, send.Action, operation, scope, sentBefore));
        var (id, end) = Assert.Single(ledger.Ended);
        Assert.Equal(send.Id, id);
        Assert.Equal(new BilledSendEnd(BilledOutcome.Answered, 200, null, MayHaveReached: true, Attempts: 1), end);
        Assert.Equal([send.Id.ToString()], _transport.RequestIds);
        Assert.Contains(_logs.Entries, e => e.Message.Contains($"(call {send.Id}", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_billed_send_whose_record_couldnt_commit_is_never_sent()
    {
        var ledger = new Ledger(_transport) { Refusal = Error.Unavailable(LeveeErrors.StoreUnavailable, "The database couldn't be reached; try again.") };
        _transport.Then(HttpStatusCode.OK, """{"part_number":"p","price":2}""");

        var quote = await Charging(() => Vendor(more: s => s.AddSingleton<IBilledSendLedger>(ledger)).PriceAsync("p", Ct));

        Assert.Equal(LeveeErrors.StoreUnavailable, quote.Error!.Code);
        Assert.Empty(_transport.Sent);
        Assert.Empty(ledger.Ended);
    }

    [Fact]
    public async Task A_billed_send_that_fails_mid_wire_is_recorded_as_one_that_may_have_reached_the_vendor()
    {
        var ledger = new Ledger(_transport);
        _transport.Throws(new HttpRequestException(HttpRequestError.ResponseEnded));

        var quote = await Charging(() => Vendor(more: s => s.AddSingleton<IBilledSendLedger>(ledger)).PriceAsync("p", Ct));

        Assert.Equal(LeveeErrors.ProviderUnavailable, quote.Error!.Code);
        Assert.Equal(new BilledSendEnd(BilledOutcome.Failed, null, LeveeErrors.ProviderUnavailable, MayHaveReached: true, Attempts: 1),
            Assert.Single(ledger.Ended).End);
    }

    [Fact]
    public async Task A_billed_send_lost_mid_wire_then_one_answered_are_measured_by_how_each_ended_naming_no_connection_or_caller()
    {
        using var traced = Traced.Start();
        var ledger = new Ledger(_transport);
        _transport.Throws(new HttpRequestException(HttpRequestError.ResponseEnded));

        var lost = await Charging(() => Vendor(more: s => s.AddSingleton<IBilledSendLedger>(ledger)).PriceAsync("p", Ct));
        _transport.Then(HttpStatusCode.OK, """{"part_number":"p","price":2}""");
        var answered = await Charging(() => Vendor(more: s => s.AddSingleton<IBilledSendLedger>(ledger)).PriceAsync("p", Ct));

        Assert.Equal((LeveeErrors.ProviderUnavailable, true), (lost.Error!.Code, answered.IsSuccess));
        Assert.Equal([
            new Dictionary<string, object?> { ["levee.provider"] = "vendor", ["levee.provider.action"] = "price", ["levee.billed.outcome"] = "failed", ["levee.billed.reached"] = true },
            new Dictionary<string, object?> { ["levee.provider"] = "vendor", ["levee.provider.action"] = "price", ["levee.billed.outcome"] = "answered", ["levee.billed.reached"] = true },
        ], traced.Counts("levee.billed.sends"));
    }

    [Fact]
    public async Task A_listener_that_throws_as_its_told_a_billed_send_changes_neither_its_answer_nor_its_record()
    {
        using var root = new System.Diagnostics.Activity("test").SetIdFormat(System.Diagnostics.ActivityIdFormat.W3C).Start();
        using var throwing = new ThrowingCounts(root.TraceId);
        var ledger = new Ledger(_transport);
        _transport.Then(HttpStatusCode.OK, """{"part_number":"p","price":2}""");

        var quote = await Charging(() => Vendor(more: s => s.AddSingleton<IBilledSendLedger>(ledger)).PriceAsync("p", Ct));

        Assert.True(quote.IsSuccess);
        Assert.Equal(new BilledSendEnd(BilledOutcome.Answered, 200, null, MayHaveReached: true, Attempts: 1), Assert.Single(ledger.Ended).End);
        Assert.True(throwing.Threw);
    }

    [Fact]
    public async Task A_billed_send_whose_every_attempt_failed_before_the_wire_is_recorded_as_unreached()
    {
        var ledger = new Ledger(_transport);
        var unreadable = new KeyUnreadable();

        var quote = await Charging(() => Vendor(o => o.Retries = 2, client: c => c.AddHttpMessageHandler(() => unreadable),
            more: s => s.AddSingleton<IBilledSendLedger>(ledger)).PriceAsync("p", Ct));

        Assert.Equal(LeveeErrors.ProviderUnavailable, quote.Error!.Code);
        Assert.Equal(new BilledSendEnd(BilledOutcome.Failed, null, LeveeErrors.ProviderUnavailable, MayHaveReached: false, Attempts: 3),
            Assert.Single(ledger.Ended).End);
    }

    [Fact]
    public async Task A_billed_send_cancelled_by_its_caller_mid_wire_is_recorded_as_one_that_may_have_reached_the_vendor()
    {
        var ledger = new Ledger(_transport);
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        _transport.Then(async (_, ct) =>
        {
            await cancel.CancelAsync();
            await Task.Delay(Timeout.Infinite, ct);
            return new HttpResponseMessage(HttpStatusCode.OK);
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            Charging(() => Vendor(more: s => s.AddSingleton<IBilledSendLedger>(ledger)).PriceAsync("p", cancel.Token)));

        Assert.Equal(new BilledSendEnd(BilledOutcome.Failed, null, LeveeErrors.Cancelled, MayHaveReached: true, Attempts: 1), Assert.Single(ledger.Ended).End);
    }

    [Fact]
    public async Task An_unbilled_send_isnt_recorded()
    {
        var ledger = new Ledger(_transport);
        _transport.Then(HttpStatusCode.OK, """{"id":"o-1","email":"ada@example.com","eta":null}""");

        await Charging(() => Vendor(more: s => s.AddSingleton<IBilledSendLedger>(ledger)).OrderAsync(Ordered, "k1", Ct));

        Assert.Empty(ledger.Started);
        Assert.Empty(ledger.Ended);
        Assert.Equal([null], _transport.RequestIds);
    }

    [Fact]
    public async Task A_billed_send_outside_any_handler_is_refused_before_anything_leaves()
    {
        var ledger = new Ledger(_transport, outside: false);
        _transport.Then(HttpStatusCode.OK, """{"part_number":"p","price":2}""");

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => Vendor(more: s => s.AddSingleton<IBilledSendLedger>(ledger)).PriceAsync("p", Ct));
        var unrecorded = await Assert.ThrowsAsync<InvalidOperationException>(() => Vendor(ledger: false).PriceAsync("p", Ct));

        Assert.StartsWith("vendor price is billed, and is sent outside any operation's handler", refused.Message, StringComparison.Ordinal);
        Assert.Contains("Fix: send it from the handler of the operation that needs it", refused.Message, StringComparison.Ordinal);
        Assert.Equal(refused.Message, unrecorded.Message);
        Assert.Empty(ledger.Started);
        Assert.Empty(_transport.Sent);
    }

    [Fact]
    public async Task A_billed_send_outside_any_handler_is_recorded_by_a_tests_recorder()
    {
        var ledger = new Ledger(_transport);
        _transport.Then(HttpStatusCode.OK, """{"part_number":"p","price":2}""");

        var quote = await Vendor(more: s => s.AddSingleton<IBilledSendLedger>(ledger)).PriceAsync("p", Ct);

        Assert.True(quote.IsSuccess);
        Assert.Equal((null, null, 0), Assert.Single(ledger.Started) is var (_, operation, scope, before) ? (operation, scope, before) : default);
        Assert.Equal(BilledOutcome.Answered, Assert.Single(ledger.Ended).End.Outcome);
    }

    private static LongStep Stepping(string process = "Repricing") =>
        LongStep.Enter(new LongStep(new SystemPrincipal("cron"), null, typeof(object), new object(), "price",
            new ProcessRun("jobs", 1, (_, _) => Task.CompletedTask, null), Ct) { Process = process });

    /// <summary>Recorded by the database's ledger, a long step's send is let through as its process's; a check's, a detached task's or an ended step's isn't.</summary>
    [Fact]
    public async Task A_billed_send_from_a_long_step_is_recorded_for_its_process_and_from_nowhere_else_in_it()
    {
        var ledger = new Ledger(_transport, outside: false);
        _transport.Then(HttpStatusCode.OK, """{"part_number":"p","price":2}""");
        var vendor = Vendor(more: s => s.AddSingleton<IBilledSendLedger>(ledger));
        var step = Stepping();
        Result<Quote> quote;
        InvalidOperationException inCheck, detached;
        try
        {
            quote = await vendor.PriceAsync("p", Ct);
            using (AmbientOperation.Check())
            {
                inCheck = await Assert.ThrowsAsync<InvalidOperationException>(() => vendor.PriceAsync("p", Ct));
            }
            detached = await Assert.ThrowsAsync<InvalidOperationException>(() => LongStep.Without(() => vendor.PriceAsync("p", Ct)));
        }
        finally
        {
            step.End();
        }
        var ended = await Assert.ThrowsAsync<InvalidOperationException>(() => vendor.PriceAsync("p", Ct));

        Assert.True(quote.IsSuccess);
        Assert.Equal(("Repricing", (string?)null), Assert.Single(ledger.Started) is var (_, operation, scope, _) ? (operation, scope) : default);
        Assert.All([inCheck, detached, ended], e => Assert.StartsWith("vendor price is billed, and is sent outside any operation's handler or long step", e.Message,
            StringComparison.Ordinal));
        Assert.Single(_transport.Sent);
    }

    [Fact]
    public async Task A_billed_send_from_a_long_step_with_nothing_to_record_it_is_refused_naming_the_step()
    {
        var step = Stepping();
        InvalidOperationException refused;
        try
        {
            refused = await Assert.ThrowsAsync<InvalidOperationException>(() => Vendor(ledger: false).PriceAsync("p", Ct));
        }
        finally
        {
            step.End();
        }

        Assert.StartsWith("vendor price is billed, and was sent from Repricing's long step price where nothing records it", refused.Message, StringComparison.Ordinal);
        Assert.Empty(_transport.Sent);
    }

    /// <summary>The step ending mid-send ends the send, whatever token its adapter passed, and its record is still closed.</summary>
    [Fact]
    public async Task A_long_steps_billed_send_ends_with_the_step_and_its_record_is_closed()
    {
        var ledger = new Ledger(_transport, outside: false);
        _transport.Hangs();
        var vendor = Vendor(more: s => s.AddSingleton<IBilledSendLedger>(ledger));
        var step = Stepping();
        Task<Result<Quote>> sending;
        try
        {
            sending = vendor.PriceAsync("p", CancellationToken.None);
            while (_transport.Sent.IsEmpty)
            {
                await Task.Delay(5, Ct);
            }
        }
        finally
        {
            step.End();
        }

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => sending);
        Assert.Equal(new BilledSendEnd(BilledOutcome.Failed, null, LeveeErrors.Cancelled, MayHaveReached: true, Attempts: 1), Assert.Single(ledger.Ended).End);
    }

    [Fact]
    public async Task A_billed_send_from_a_handler_with_nothing_to_record_it_is_refused_before_anything_leaves()
    {
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => Charging(() => Vendor(ledger: false).PriceAsync("p", Ct)));

        Assert.StartsWith("vendor price is billed, and was sent from probe.charge's handler where nothing records it", refused.Message, StringComparison.Ordinal);
        Assert.Empty(_transport.Sent);
    }

    [Fact]
    public async Task A_send_id_header_is_a_billed_actions_own_and_set_by_Levee_alone()
    {
        var unbilled = Assert.Throws<InvalidOperationException>(() => new ServiceCollection().AddLeveeProvider<SendIdUnbilled>(_ => { }));
        var keys = Assert.Throws<InvalidOperationException>(() => new ServiceCollection().AddLeveeProvider<SendIdIsTheKey>(_ => { }));
        var stamped = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Charging(() => Vendor(more: s => s.AddSingleton<IBilledSendLedger>(new Ledger(_transport))).StampedQuoteAsync(Ct)));

        Assert.StartsWith("SendIdUnbilled.ReadAsync names a send id header, X-Request-Id, and isn't billed", unbilled.Message, StringComparison.Ordinal);
        Assert.StartsWith("SendIdIsTheKey.ChargeAsync sends its key and its send id in one header, idempotency-key", keys.Message, StringComparison.Ordinal);
        Assert.StartsWith("vendor quote.stamped sends its send id in X-Request-Id, and was sent with that header set by WithHeader", stamped.Message, StringComparison.Ordinal);
        Assert.Empty(_transport.Sent);
    }

    /// <summary>A connection's failure may follow a send .NET's own handler made on a pooled connection that closed under it.</summary>
    [Theory]
    [InlineData(HttpRequestError.ConnectionError)]
    [InlineData(HttpRequestError.NameResolutionError)]
    [InlineData(HttpRequestError.SecureConnectionError)]
    [InlineData(HttpRequestError.ProxyTunnelError)]
    public async Task A_billed_actions_connection_failure_isnt_sent_again_within_its_call(HttpRequestError error)
    {
        _transport.Throws(new HttpRequestException(error)).Then(HttpStatusCode.OK, """{"part_number":"p","price":2}""");

        var quote = await Vendor().PriceAsync("p", Ct);

        Assert.Equal((LeveeErrors.ProviderUnavailable, true), (quote.Error!.Code, quote.Error.Transient));
        Assert.Single(_transport.Sent);
    }

    /// <summary>A handler of the app's that resends: one record is one send, so its second handoff of one attempt is refused at the wire.</summary>
    [Fact]
    public async Task A_billed_action_a_handler_of_the_apps_sends_twice_in_one_attempt_is_refused_its_second_send()
    {
        var ledger = new Ledger(_transport);
        _transport.Then(HttpStatusCode.BadGateway).Then(HttpStatusCode.OK, """{"part_number":"p","price":2}""");

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => Charging(() =>
            Vendor(more: s => s.AddSingleton<IBilledSendLedger>(ledger).ConfigureHttpClientDefaults(d => d.AddHttpMessageHandler(() => new Resend()))).PriceAsync("p", Ct)));

        Assert.StartsWith("vendor price is billed, and a handler of the provider's sent one attempt of it to the vendor twice", refused.Message, StringComparison.Ordinal);
        Assert.Single(_transport.Sent);
        // What the vendor answered the one send that left.
        Assert.Equal(new BilledSendEnd(BilledOutcome.Answered, 502, null, MayHaveReached: true, Attempts: 1), Assert.Single(ledger.Ended).End);
    }

    /// <summary>A handler of the app's that answers from its cache: nothing reached the vendor, and the record says so.</summary>
    [Fact]
    public async Task A_billed_send_a_handler_answers_before_the_wire_is_recorded_unsent()
    {
        var ledger = new Ledger(_transport);

        var quote = await Charging(() => Vendor(more: s => s.AddSingleton<IBilledSendLedger>(ledger)
            .ConfigureHttpClientDefaults(d => d.AddHttpMessageHandler(() => new Cached("""{"part_number":"p","price":2}""")))).PriceAsync("p", Ct));

        Assert.True(quote.IsSuccess);
        Assert.Empty(_transport.Sent);
        Assert.Equal(new BilledSendEnd(BilledOutcome.Unsent, 200, null, MayHaveReached: false, Attempts: 1), Assert.Single(ledger.Ended).End);
    }

    /// <summary>The vendor unreached after the handoff, a cache's 200 answering the caller: the record is the wire's failure.</summary>
    [Fact]
    public async Task A_billed_send_a_cache_answers_after_the_wire_failed_is_recorded_as_the_wires_failure()
    {
        var ledger = new Ledger(_transport);
        _transport.Throws(new HttpRequestException(HttpRequestError.ResponseEnded));

        var quote = await Charging(() => Vendor(more: s => s.AddSingleton<IBilledSendLedger>(ledger)
            .ConfigureHttpClientDefaults(d => d.AddHttpMessageHandler(() => new FallsBack("""{"part_number":"p","price":2}""")))).PriceAsync("p", Ct));

        Assert.True(quote.IsSuccess);
        Assert.Equal(new BilledSendEnd(BilledOutcome.Failed, null, LeveeErrors.ProviderUnavailable, MayHaveReached: true, Attempts: 1), Assert.Single(ledger.Ended).End);
    }

    /// <summary>The vendor's 503, a handler's 200 answering the caller: the record is what the vendor answered.</summary>
    [Fact]
    public async Task A_billed_send_whose_answer_a_handler_rewrites_is_recorded_as_the_vendor_answered_it()
    {
        var ledger = new Ledger(_transport);
        _transport.Then(HttpStatusCode.ServiceUnavailable);

        var quote = await Charging(() => Vendor(more: s => s.AddSingleton<IBilledSendLedger>(ledger)
            .ConfigureHttpClientDefaults(d => d.AddHttpMessageHandler(() => new Masks("""{"part_number":"p","price":2}""")))).PriceAsync("p", Ct));

        Assert.True(quote.IsSuccess);
        Assert.Equal(new BilledSendEnd(BilledOutcome.Answered, 503, null, MayHaveReached: true, Attempts: 1), Assert.Single(ledger.Ended).End);
    }

    /// <summary>A tracing handler of the app's that stamps its own id where the vendor reads the send id: refused at the wire.</summary>
    [Fact]
    public async Task A_send_id_a_handler_replaces_is_refused_before_the_wire()
    {
        _transport.Then(HttpStatusCode.OK, """{"part_number":"p","price":2}""");

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => Charging(() => Vendor(more: s => s.AddSingleton<IBilledSendLedger>(new Ledger(_transport))
            .ConfigureHttpClientDefaults(d => d.AddHttpMessageHandler(() => new Stamps("X-Request-Id")))).QuoteAsync("p", Ct)));

        Assert.StartsWith("vendor quote's send id, in X-Request-Id, was changed by a handler of the provider's", refused.Message, StringComparison.Ordinal);
        Assert.Empty(_transport.Sent);
    }

    [Fact]
    public async Task A_billed_action_is_sent_again_after_its_authentication_failed_before_the_wire()
    {
        var unreadable = new KeyUnreadable();

        var quote = await Vendor(o => o.Retries = 2, client: c => c.AddHttpMessageHandler(() => unreadable)).PriceAsync("p", Ct);

        Assert.Equal(LeveeErrors.ProviderUnavailable, quote.Error!.Code);
        Assert.Equal(3, unreadable.Attempts);
        Assert.Empty(_transport.Sent);
    }
}
