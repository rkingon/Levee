using System.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;

namespace Levee.Tests;

public sealed class TelemetryTests
{
    private static readonly Member Ada = new("ada", "acme");
    private readonly Store _store = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private Dispatcher Build(Action<IServiceCollection>? more = null) =>
        DispatcherTests.Services(_store, new Outcomes(), more: more).GetRequiredService<Dispatcher>();

    private static object? Tag(Activity span, string name) => span.GetTagItem(name);

    [Fact]
    public async Task A_committed_write_says_its_handler_ran_and_its_transaction_committed_and_names_no_one()
    {
        using var traced = Traced.Start();

        await Build().SendAsync(new Remember("acme", "milk", "1234"), Ada, Ct);

        var span = traced.Span("probe.remember");
        Assert.Equal(ActivityKind.Internal, span.Kind);
        Assert.Equal(("probe.remember", "send", "scoped", true, "committed"),
            (Tag(span, "levee.operation"), Tag(span, "levee.call"), Tag(span, "levee.scope.kind"), Tag(span, "levee.handler.ran"),
                Tag(span, "levee.transaction.outcome")));
        Assert.Null(Tag(span, "levee.error.code"));
        Assert.Equal(ActivityStatusCode.Unset, span.Status);
        var measured = Assert.Single(traced.Measurements);
        Assert.Equal(("levee.operation.duration", "s"), (measured.Instrument, measured.Unit));
        Assert.True(measured.Value >= 0);
        Assert.Equal(new Dictionary<string, object?>
        {
            ["levee.operation"] = "probe.remember",
            ["levee.call"] = "send",
            ["levee.entry"] = "app",
            ["levee.transaction.outcome"] = "committed",
        }, measured.Tags);
        // Neither the caller nor the scope they acted in is ever an attribute: a trace isn't where personal data goes.
        Assert.DoesNotContain(span.TagObjects, t => t.Value is "ada" or "acme");
    }

    [Fact]
    public async Task A_refusal_by_the_access_policy_is_no_error_and_names_the_policy_that_refused()
    {
        using var traced = Traced.Start();

        var refused = await Build().SendAsync(new Remember("globex", "milk", "1234"), Ada, Ct);

        Assert.Equal("access.tenant", refused.Error!.Code);
        var span = traced.Span("probe.remember");
        Assert.Equal(("access_policy", "Levee.Tests.TestAccess", false, "forbidden", "access.tenant"),
            (Tag(span, "levee.refused_by"), Tag(span, "levee.access_policy"), Tag(span, "levee.handler.ran"), Tag(span, "levee.error.kind"),
                Tag(span, "levee.error.code")));
        // Refused before the unit of work opens: there was no transaction.
        Assert.Null(Tag(span, "levee.transaction.outcome"));
        Assert.Equal(ActivityStatusCode.Unset, span.Status);
        Assert.Null(Tag(span, "error.type"));
        var refusal = Assert.Single(span.Events);
        Assert.Equal("levee.access.refused", refusal.Name);
        Assert.Contains(refusal.Tags, t => t is { Key: "levee.error.code", Value: "access.tenant" });
        Assert.DoesNotContain("error.type", Assert.Single(traced.Measurements).Tags.Keys);
    }

    [Fact]
    public async Task A_refusal_by_an_admission_names_which_one_and_says_the_handler_never_ran()
    {
        using var traced = Traced.Start();

        await Build(s => s.AddScoped<IAdmission, RefuseEverything>()).SendAsync(new Remember("acme", "milk", "1234"), Ada, Ct);

        var span = traced.Span("probe.remember");
        Assert.Equal(("admission", "Levee.Tests.RefuseEverything", false, "rolled_back", "admission.closed"),
            (Tag(span, "levee.refused_by"), Tag(span, "levee.admission"), Tag(span, "levee.handler.ran"), Tag(span, "levee.transaction.outcome"),
                Tag(span, "levee.error.code")));
        Assert.Equal(ActivityStatusCode.Unset, span.Status);
        Assert.Equal("levee.admission.refused", Assert.Single(span.Events).Name);
    }

    [Fact]
    public async Task A_handlers_own_failure_is_an_outcome_of_the_domain_not_an_error()
    {
        using var traced = Traced.Start();

        await Build().SendAsync(new Refuse(), Ada, Ct);

        var span = traced.Span("probe.refuse");
        Assert.Equal((true, "rolled_back", "validation", "probe.refused"),
            (Tag(span, "levee.handler.ran"), Tag(span, "levee.transaction.outcome"), Tag(span, "levee.error.kind"), Tag(span, "levee.error.code")));
        Assert.Null(Tag(span, "levee.refused_by"));
        Assert.Equal(ActivityStatusCode.Unset, span.Status);
    }

    [Fact]
    public async Task Only_a_bug_is_an_error()
    {
        using var traced = Traced.Start();

        var failed = await Build().SendAsync(new Crash(), Ada, Ct);

        var span = traced.Span("probe.crash");
        Assert.Equal(ActivityStatusCode.Error, span.Status);
        Assert.Equal(("internal", "internal", true, "rolled_back"),
            (Tag(span, "error.type"), Tag(span, "levee.error.kind"), Tag(span, "levee.handler.ran"), Tag(span, "levee.transaction.outcome")));
        // The trace a caller quotes is the span's.
        Assert.Equal(span.TraceId.ToHexString(), failed.Error!.Trace);
        Assert.Equal("internal", Assert.Single(traced.Measurements).Tags["error.type"]);
    }

    [Fact]
    public async Task A_commit_whose_answer_was_lost_is_left_unknown_not_guessed()
    {
        _store.LoseCommits = true;
        using var traced = Traced.Start();

        var lost = await Build().SendAsync(new Remember("acme", "milk", "1234"), Ada, Ct);

        Assert.Equal(LeveeErrors.StoreUnavailable, lost.Error!.Code);
        var span = traced.Span("probe.remember");
        Assert.Equal((true, "unknown"), (Tag(span, "levee.handler.ran"), Tag(span, "levee.transaction.outcome")));
        Assert.Equal(ActivityStatusCode.Unset, span.Status);
        Assert.Equal("unknown", Assert.Single(traced.Measurements).Tags["levee.transaction.outcome"]);
    }

    [Fact]
    public async Task A_repeat_answered_from_its_key_says_its_handler_never_ran_again()
    {
        var dispatcher = Build();
        var name = $"n{Guid.NewGuid():N}";
        using var traced = Traced.Start();

        await dispatcher.SendAsync(new Count("acme", name), Ada, "key-1", Ct);
        await dispatcher.SendAsync(new Count("acme", name), Ada, "key-1", Ct);

        var (first, again) = (traced.Spans[0], traced.Spans[1]);
        Assert.Equal(("claimed", true, "committed"), (Tag(first, "levee.idempotency.claim"), Tag(first, "levee.handler.ran"), Tag(first, "levee.transaction.outcome")));
        // Nothing written the second time, so nothing committed.
        Assert.Equal(("kept", false, "rolled_back"), (Tag(again, "levee.idempotency.claim"), Tag(again, "levee.handler.ran"), Tag(again, "levee.transaction.outcome")));
    }

    [Fact]
    public async Task A_metric_is_tagged_only_with_codes_the_catalog_declares()
    {
        using var traced = Traced.Start();

        await Build().SendAsync(new Odd(), Ada, Ct);

        Assert.Equal("probe.odd", Tag(traced.Span("probe.odd"), "levee.error.code"));
        Assert.Equal("_OTHER", Assert.Single(traced.Measurements).Tags["levee.error.code"]);
    }

    [Fact]
    public async Task A_subscription_opening_is_a_call_of_its_own_refused_as_an_operation_is()
    {
        using var traced = Traced.Start();

        var opened = await Build().SubscribeAsync(new Ticks(1), Ada, Ct);
        var refused = await Build(s => s.AddScoped<IAdmission, RefuseEverything>()).SubscribeAsync(new Ticks(1), Ada, Ct);

        Assert.True(opened.IsSuccess);
        Assert.False(refused.IsSuccess);
        var (open, closed) = (traced.Spans[0], traced.Spans[1]);
        Assert.Equal(("probe.ticks", "open", "platform"), (open.DisplayName, Tag(open, "levee.call"), Tag(open, "levee.scope.kind")));
        Assert.Null(Tag(open, "levee.error.code"));
        // A subscription runs no handler as it opens, and holds no transaction.
        Assert.Null(Tag(open, "levee.handler.ran"));
        Assert.Null(Tag(open, "levee.transaction.outcome"));
        Assert.Equal(("admission", "Levee.Tests.RefuseEverything", "admission.closed"),
            (Tag(closed, "levee.refused_by"), Tag(closed, "levee.admission"), Tag(closed, "levee.error.code")));
        Assert.All(traced.Measurements, m => Assert.Equal("open", m.Tags["levee.call"]));
    }

    [Fact]
    public async Task An_admissions_own_transaction_is_told_as_a_subscription_opens_and_as_it_is_rechecked()
    {
        var admitting = Build(s => s.AddSingleton(new Gate()).AddScoped<IAdmission, HeldAtGate>());
        using var traced = Traced.Start();

        var opened = (await admitting.OpenFromClientAsync(Entry.Http, "probe.ticks", JsonSerializer.SerializeToElement(new { count = 1 }), Ada, Ct)).Value;
        await admitting.RecheckAsync(opened, Ada, Ct);
        await Build(s => s.AddScoped<IAdmission, RefuseEverything>()).SubscribeAsync(new Ticks(1), Ada, Ct);

        // Read-only, with nothing to commit: each admission's transaction ends rolled back, admitted or not, and says so.
        Assert.Equal(["open", "open", "recheck"], traced.Spans.Select(s => (string)Tag(s, "levee.call")!).Order(StringComparer.Ordinal));
        Assert.All(traced.Spans, s => Assert.Equal("rolled_back", Tag(s, "levee.transaction.outcome")));
        Assert.All(traced.Measurements, m => Assert.Equal("rolled_back", m.Tags["levee.transaction.outcome"]));
    }

    [Fact]
    public void A_kind_ErrorKind_doesnt_name_is_no_error_at_all()
    {
        // What a metric's kind dimension is bounded by: no error carries a kind outside the closed set.
        Assert.Throws<ArgumentOutOfRangeException>(() => Error.Of((ErrorKind)23741, "probe.odd", "Odd."));
    }

    [Fact]
    public void A_problem_whose_kind_isnt_one_is_not_the_platforms_own()
    {
        var problem = new ProblemView("Internal Server Error", 500, "Odd.", "probe.odd", (ErrorKind)23741, false, "trace", null);

        var read = ContractWire.ReadProblem(problem, 500, null, why => Error.Unavailable(LeveeErrors.Unreachable, why));

        Assert.Equal(LeveeErrors.Unreachable, read.Code);
    }

    public static TheoryData<bool> Repeats() => [true, false];

    /// <summary>A bug the same call meets every time is answered internal and not transient, and read back by a client as it was answered.</summary>
    [Theory]
    [MemberData(nameof(Repeats))]
    public void An_internal_failure_says_whether_the_same_call_may_succeed_later(bool repeats)
    {
        var answered = Error.Internal("trace", repeats);

        var read = ContractWire.ReadProblem(ProblemView.From(answered, "trace"), 500, null, why => Error.Unavailable(LeveeErrors.Unreachable, why));

        Assert.Equal(!repeats, answered.Transient);
        Assert.Equal((ErrorKind.Internal, !repeats), (read.Kind, read.Transient));
    }

    [Fact]
    public async Task A_recheck_is_a_span_of_its_own_that_names_what_ended_the_stream()
    {
        var dispatcher = Build();
        var opened = (await dispatcher.OpenFromClientAsync(Entry.Http, "probe.ticks", JsonSerializer.SerializeToElement(new { count = 1 }), Ada, Ct)).Value;
        using var traced = Traced.Start();

        var held = await dispatcher.RecheckAsync(opened, Ada, Ct);
        // The same subject, now holding credentials the policy refuses.
        var ended = await dispatcher.RecheckAsync(opened, new Key("ada", "acme"), Ct);

        Assert.Null(held);
        Assert.Equal("access.unknown", ended!.Code);
        Assert.All(traced.Spans, s => Assert.Equal(("probe.ticks recheck", "recheck"), (s.DisplayName, Tag(s, "levee.call"))));
        Assert.Null(Tag(traced.Spans[0], "levee.error.code"));
        Assert.Equal(("access_policy", "access.unknown"), (Tag(traced.Spans[1], "levee.refused_by"), Tag(traced.Spans[1], "levee.error.code")));
    }

    [Fact]
    public async Task An_app_subscribes_by_the_names_Levee_publishes()
    {
        Assert.Equal(LeveeTelemetry.ActivitySourceName, Dispatcher.Source.Name);
        using var traced = Traced.Start();

        await Build().SendAsync(new Echo("hi"), Ada, Ct);

        // The listeners subscribed by LeveeTelemetry's names alone, and heard both.
        Assert.Equal("probe.echo", traced.Span("probe.echo").DisplayName);
        Assert.Equal("levee.operation.duration", Assert.Single(traced.Measurements).Instrument);
    }

    private static void Cancelled(Measured measured, string call) =>
        Assert.Equal((call, "unavailable", LeveeErrors.Cancelled), (measured.Tags["levee.call"], measured.Tags["levee.error.kind"], measured.Tags["levee.error.code"]));

    [Fact]
    public async Task A_send_its_caller_cancels_is_measured_once_as_cancelled()
    {
        using var traced = Traced.Start();
        using var cancel = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Build().SendAsync(new Wait(), Ada, cancel.Token));

        Cancelled(Assert.Single(traced.Measurements), "send");
        Assert.Equal((true, "rolled_back"), (Tag(traced.Span("probe.wait"), "levee.handler.ran"), Tag(traced.Span("probe.wait"), "levee.transaction.outcome")));
    }

    [Fact]
    public async Task A_subscription_cancelled_as_it_opens_is_measured_once_as_cancelled()
    {
        var gate = new Gate { Held = true };
        using var traced = Traced.Start();
        using var cancel = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            Build(s => s.AddSingleton(gate).AddScoped<IAdmission, HeldAtGate>()).SubscribeAsync(new Ticks(1), Ada, cancel.Token));

        Cancelled(Assert.Single(traced.Measurements), "open");
    }

    [Fact]
    public async Task A_recheck_its_caller_cancels_is_measured_once_as_cancelled()
    {
        var gate = new Gate();
        var dispatcher = Build(s => s.AddSingleton(gate).AddScoped<IAdmission, HeldAtGate>());
        var opened = (await dispatcher.OpenFromClientAsync(Entry.Http, "probe.ticks", JsonSerializer.SerializeToElement(new { count = 1 }), Ada, Ct)).Value;
        gate.Held = true;
        using var traced = Traced.Start();
        using var cancel = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => dispatcher.RecheckAsync(opened, Ada, cancel.Token));

        Cancelled(Assert.Single(traced.Measurements), "recheck");
        Assert.Equal(LeveeErrors.Cancelled, Tag(traced.Span("probe.ticks recheck"), "levee.error.code"));
    }

    [Fact]
    public async Task A_write_whose_process_attempt_was_superseded_never_ran_and_rolled_back()
    {
        // A process's run: what it sends may run again.
        var principal = new Member("ada", "acme", Admin: true);
        Dispatcher.HoldToAttempt(principal, new ProcessRun("jobs", 1, (_, _) => throw new AttemptSuperseded(new InvalidOperationException("taken over")), seal: null));
        using var traced = Traced.Start();

        await Assert.ThrowsAsync<AttemptSuperseded>(() => Build().SendAsync(new ChildWrites(Guid.CreateVersion7()), principal, Ct));

        var span = traced.Span("probe.child_writes");
        Assert.Equal((false, "rolled_back", LeveeErrors.Cancelled), (Tag(span, "levee.handler.ran"), Tag(span, "levee.transaction.outcome"), Tag(span, "levee.error.code")));
        Cancelled(Assert.Single(traced.Measurements), "send");
    }

    [Fact]
    public async Task An_access_policy_that_throws_is_a_bug_before_any_transaction()
    {
        using var traced = Traced.Start();

        var failed = await Build(s => s.AddSingleton<IAccessPolicy, ThrowingPolicy>()).SendAsync(new Remember("acme", "milk", "1234"), Ada, Ct);

        var span = traced.Span("probe.remember");
        Assert.Equal((ActivityStatusCode.Error, false), (span.Status, Tag(span, "levee.handler.ran")));
        Assert.Null(Tag(span, "levee.refused_by"));
        Assert.Null(Tag(span, "levee.transaction.outcome"));
        Assert.Equal(span.TraceId.ToHexString(), failed.Error!.Trace);
    }

    [Fact]
    public async Task An_admission_that_throws_is_a_bug_and_the_handler_never_ran()
    {
        using var traced = Traced.Start();

        await Build(s => s.AddScoped<IAdmission, ThrowingAdmission>()).SendAsync(new Remember("acme", "milk", "1234"), Ada, Ct);

        var span = traced.Span("probe.remember");
        Assert.Equal((ActivityStatusCode.Error, false, "rolled_back"), (span.Status, Tag(span, "levee.handler.ran"), Tag(span, "levee.transaction.outcome")));
    }

    [Fact]
    public async Task A_handler_that_cant_be_built_never_ran()
    {
        using var traced = Traced.Start();

        await Build(s => s.AddScoped<IOperationHandler<Echo, EchoView>>(_ => throw new InvalidOperationException("a dependency that won't resolve")))
            .SendAsync(new Echo("hi"), Ada, Ct);

        var span = traced.Span("probe.echo");
        Assert.Equal((ActivityStatusCode.Error, false, "rolled_back"), (span.Status, Tag(span, "levee.handler.ran"), Tag(span, "levee.transaction.outcome")));
    }

    [Fact]
    public async Task Input_refused_as_it_is_read_is_a_call_observed()
    {
        var dispatcher = Build();
        using var traced = Traced.Start();

        var sent = await dispatcher.SendJsonAsync(Entry.App, "probe.echo", JsonSerializer.SerializeToElement(new { said = "hi" }), Ada, Ct);
        var subscribed = await dispatcher.SubscribeJsonAsync(Entry.App, "probe.ticks", JsonSerializer.SerializeToElement(new { count = "many" }), Ada, Ct);

        Assert.Equal((LeveeErrors.InvalidInput, LeveeErrors.InvalidInput), (sent.Error!.Code, subscribed.Error!.Code));
        Assert.Equal([("send", LeveeErrors.InvalidInput), ("open", LeveeErrors.InvalidInput)],
            traced.Spans.Select(s => (Tag(s, "levee.call"), Tag(s, "levee.error.code"))));
        Assert.Equal(false, Tag(traced.Spans[0], "levee.handler.ran"));
        Assert.Equal(2, traced.Measurements.Count);
    }

    [Fact]
    public async Task A_scope_that_throws_as_a_subscription_opens_names_the_trace_of_its_own_span()
    {
        // No span of the test's: the trace the bug quotes is the one its call started.
        Assert.Null(Activity.Current);
        var dispatcher = Build();
        using var traced = Traced.Unrooted();

        var failed = await dispatcher.OpenFromClientAsync(Entry.Http, "probe.mine_stream", JsonSerializer.SerializeToElement(new { }), new UnreadableScope("ada"), Ct);

        Assert.Equal(ErrorKind.Internal, failed.Error!.Kind);
        var span = Assert.Single(traced.InTrace(failed.Error.Trace!));
        Assert.Equal(("probe.mine_stream", "open", ActivityStatusCode.Error), (span.DisplayName, Tag(span, "levee.call"), span.Status));
    }

    /// <summary>Holds an admission until its caller gives up, while <see cref="Held"/>.</summary>
    private sealed class Gate
    {
        public volatile bool Held;
    }

    private sealed class HeldAtGate(Gate gate) : IAdmission
    {
        public async Task<Error?> AdmitAsync(IOperation operation, OperationContext context, CancellationToken ct)
        {
            if (gate.Held)
            {
                await Task.Delay(Timeout.Infinite, ct);
            }
            return null;
        }
    }

    private sealed class ThrowingPolicy : IAccessPolicy
    {
        public ValueTask<Error?> AuthorizeAsync(AccessRequest request, CancellationToken ct) => throw new InvalidOperationException("the policy's own bug");
    }

    private sealed class ThrowingAdmission : IAdmission
    {
        public Task<Error?> AdmitAsync(IOperation operation, OperationContext context, CancellationToken ct) =>
            throw new InvalidOperationException("the admission's own bug");
    }

    private sealed record UnreadableScope(string Subject) : Principal(Subject), IScopedPrincipal
    {
        string IScopedPrincipal.ScopeKey => throw new InvalidOperationException("a scope that can't be read");
    }
}

/// <summary>The meter on its own, as an app that exports metrics and no traces has it: nothing else listens while it runs.</summary>
[CollectionDefinition(nameof(MetricsAlone), DisableParallelization = true)]
public sealed class MetricsAlone;

[Collection(nameof(MetricsAlone))]
public sealed class MetricsAloneTests
{
    // Alone: armed, its listener throws as any instrument of Levee's meter is published, whichever test made it.
    [Fact]
    public void A_listener_that_throws_as_the_meter_publishes_its_instrument_never_breaks_the_dispatcher()
    {
        // Levee loaded afresh, so its types are made again here, as they are once in an app's life; the listener is the
        // process's, as an app's exporter is.
        var fresh = new System.Runtime.Loader.AssemblyLoadContext("levee-fresh", isCollectible: true);
        var armed = 0;
        using var throwing = new System.Diagnostics.Metrics.MeterListener
        {
            InstrumentPublished = (instrument, _) =>
            {
                if (Volatile.Read(ref armed) == 1 && instrument.Meter.Name == LeveeTelemetry.MeterName)
                {
                    throw new InvalidOperationException("a listener, failing");
                }
            },
        };
        throwing.Start();
        Interlocked.Exchange(ref armed, 1);
        try
        {
            var levee = fresh.LoadFromAssemblyPath(typeof(Dispatcher).Assembly.Location);

            var source = levee.GetType("Levee.Dispatcher")!.GetField("Source")!.GetValue(null);
            var measure = levee.GetType("Levee.Telemetry")!.GetMethod("Measure", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!;
            measure.Invoke(null, [0.1, new TagList(), Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance, "probe.echo"]);
            measure.Invoke(null, [0.1, new TagList(), Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance, "probe.echo"]);

            Assert.NotNull(source);
        }
        finally
        {
            fresh.Unload();
        }
    }

    [Fact]
    public async Task An_app_collecting_metrics_but_no_traces_gets_every_measurement()
    {
        Assert.False(Dispatcher.Source.HasListeners());
        using var traced = Traced.Metrics();

        await DispatcherTests.Services(new Store(), new Outcomes()).GetRequiredService<Dispatcher>()
            .SendAsync(new Refuse(), new Member("ada", "acme"), TestContext.Current.CancellationToken);

        var measured = Assert.Single(traced.Measurements);
        Assert.Equal(("probe.refuse", "send", "probe.refused", "rolled_back"),
            (measured.Tags["levee.operation"], measured.Tags["levee.call"], measured.Tags["levee.error.code"], measured.Tags["levee.transaction.outcome"]));
    }
}
