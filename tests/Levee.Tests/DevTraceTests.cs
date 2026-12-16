using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;

namespace Levee.Tests;

/// <summary>
/// Run alone: a dev sink turns capture on for the whole process (its SQL listener, the gate every capture reads), so a test that
/// counts sinks, or listens to Npgsql's source, can't share the process with one that makes a sink.
/// </summary>
[CollectionDefinition(nameof(DevCaptureAlone), DisableParallelization = true)]
public sealed class DevCaptureAlone;

/// <summary>What a Host under <c>dotnet levee dev</c> records of each call: who, what it did, its SQL stripped, how it ended, in Levee's words alone.</summary>
[Collection(nameof(DevCaptureAlone))]
public sealed class DevTraceTests
{
    private static readonly Member Ada = new("ada", "acme");

    // Letters no timestamp, duration or hex id is written with, so its absence from a trace means only that it wasn't put there.
    private const string Pin = "pin-wxyz";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Dispatcher Build(RecordingSink? sink) =>
        DispatcherTests.Services(new Store(), new Outcomes(), more: s =>
        {
            if (sink is not null)
            {
                s.AddSingleton<DevSink>(sink);
            }
        }).GetRequiredService<Dispatcher>();

    [Fact]
    public async Task A_write_is_one_call_its_steps_in_order_and_who_made_it()
    {
        using var sink = new RecordingSink();

        await Build(sink).SendAsync(new Remember("acme", "milk", Pin), Ada, Ct);

        var trace = Assert.Single(sink.Traces);
        Assert.Matches("^[0-9a-f]{32}$", trace.CallId);
        Assert.Equal(("probe.remember", DevCallKind.Operation, "app"), (trace.Operation, trace.Kind, trace.Entry));
        Assert.Equal(new DevPrincipal("ada", DevPrincipalKind.Member, "acme"), trace.Principal);
        Assert.Null(trace.LinkedCallId);
        Assert.Null(trace.ParentCallId);
        var steps = trace.Steps.Select(s => s.Name).ToList();
        Assert.Equal([DevStepName.Scope, DevStepName.Authorize], steps.Take(2));
        // The commit is the transaction's, from its opening: the handler runs inside it.
        var commit = Assert.Single(trace.Steps, s => s.Name == DevStepName.Commit);
        var handler = Assert.Single(trace.Steps, s => s.Name == DevStepName.Handler);
        Assert.Equal("committed", commit.Detail);
        Assert.True(commit.At <= handler.At && commit.At.AddMilliseconds(commit.DurationMs) >= handler.At.AddMilliseconds(handler.DurationMs));
        Assert.Equal(new DevOutcome(DevStatus.Ok, null, null, null, null), trace.Outcome);
        // Nothing the caller sent is a trace's: its input, a secret above all, isn't there to leak.
        Assert.DoesNotContain(Pin, JsonSerializer.Serialize(trace, DevJson.Wire), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_clients_call_is_a_clients_and_a_held_one_names_the_holder_it_ran_as()
    {
        using var sink = new RecordingSink();
        var dispatcher = Build(sink);

        await dispatcher.SendAsync(new HolderRead("acme"), new Agent("agent-1", "acme", "agent:1"), Ct);
        await dispatcher.SendAsync(new HolderRead("acme"), new Key("key-1", "acme"), Ct);
        // Refused before it ran in a scope: still the holder its caller holds.
        await dispatcher.SendAsync(new HolderRead("globex"), new Agent("agent-1", "acme", "agent:1"), Ct);
        await dispatcher.SendAsync(new HolderRead("acme"), Ada, Ct);

        Assert.Equal([
            new DevPrincipal("agent-1", DevPrincipalKind.Client, "acme") { Holder = "agent:1" },
            new DevPrincipal("key-1", DevPrincipalKind.Client, "acme"),
            new DevPrincipal("agent-1", DevPrincipalKind.Client, null) { Holder = "agent:1" },
            new DevPrincipal("ada", DevPrincipalKind.Member, "acme"),
        ], sink.Traces.Select(t => t.Principal));
        Assert.Contains("\"holder\":\"agent:1\"", JsonSerializer.Serialize(sink.Traces.First(), DevJson.Wire), StringComparison.Ordinal);
        Assert.DoesNotContain("\"holder\":", JsonSerializer.Serialize(sink.Traces.Last(), DevJson.Wire), StringComparison.Ordinal);
    }

    [Fact]
    public void A_runs_caller_is_as_the_app_declares_it_and_a_stored_jobs_as_whoever_enqueued_it()
    {
        using var sink = new RecordingSink();
        Principal[] callers =
        [
            new JobPrincipal("agent-1", System: false, "acme") { Holder = "agent:1" },
            new JobPrincipal("ada", System: false, "acme") { Member = true },
            new BackOffice("ops", new HashSet<string> { "member" }),
        ];

        foreach (var caller in callers)
        {
            DevCapture.Run(sink, DevCallKind.Job, "probe.dev_outer", "job", caller, "acme", DateTimeOffset.UtcNow)!.EndRun(DevRunEnding.Completed);
        }

        Assert.Equal([
            new DevPrincipal("agent-1", DevPrincipalKind.Client, "acme") { Holder = "agent:1" },
            new DevPrincipal("ada", DevPrincipalKind.Member, "acme"),
            new DevPrincipal("ops", DevPrincipalKind.Platform, "acme"),
        ], sink.Traces.Select(t => t.Principal));
    }

    [Fact]
    public async Task A_refusal_names_who_refused_it_and_carries_none_of_their_words()
    {
        using var sink = new RecordingSink();

        await Build(sink).SendAsync(new Remember("globex", "milk", Pin), Ada, Ct);

        var trace = Assert.Single(sink.Traces);
        Assert.Equal(new DevOutcome(DevStatus.Refused, "access.tenant", "access policy Levee.Tests.TestAccess", null, null), trace.Outcome);
        Assert.Contains(trace.Steps, s => s.Name == DevStepName.Authorize && s.Detail == "refused by access policy Levee.Tests.TestAccess: access.tenant");
        Assert.DoesNotContain(trace.Steps, s => s.Name == DevStepName.Handler);
    }

    [Fact]
    public async Task A_handlers_failure_is_its_code_never_its_message()
    {
        using var sink = new RecordingSink();

        await Build(sink).SendAsync(new Refuse(), Ada, Ct);

        var trace = Assert.Single(sink.Traces);
        Assert.Equal(new DevOutcome(DevStatus.Refused, "probe.refused", null, null, null), trace.Outcome);
        Assert.Contains(trace.Steps, s => s.Name == DevStepName.Handler && s.Detail == "failed: probe.refused");
        Assert.Contains(trace.Steps, s => s.Name == DevStepName.Rollback);
    }

    [Fact]
    public async Task A_bug_that_is_one_of_Levees_checks_names_the_check_and_its_declared_fix()
    {
        using var sink = new RecordingSink();

        await Build(sink).SendAsync(new DevCheck(Check: true), Ada, Ct);

        var outcome = Assert.Single(sink.Traces).Outcome;
        Assert.Equal((DevStatus.Failed, LeveeErrors.Internal, "PrincipalChecks.BlankSubject"), (outcome.Status, outcome.ErrorCode, outcome.Rule));
        Assert.StartsWith("resolve a non-blank subject where the Host authenticates the caller", outcome.Fix, StringComparison.Ordinal);
        Assert.StartsWith("Something went wrong on our side.", outcome.Message, StringComparison.Ordinal);
        // The fix as declared, its holes "…": never what the check filled them with.
        Assert.DoesNotContain(DevCheckHandler.Filled, JsonSerializer.Serialize(outcome, DevJson.Wire), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Any_other_bug_is_answered_in_Levees_words_and_its_exceptions_type_never_its_text()
    {
        using var sink = new RecordingSink();

        await Build(sink).SendAsync(new DevCheck(Check: false), Ada, Ct);

        var outcome = Assert.Single(sink.Traces).Outcome;
        Assert.Equal((DevStatus.Failed, LeveeErrors.Internal, null, null, "System.InvalidOperationException"),
            (outcome.Status, outcome.ErrorCode, outcome.Rule, outcome.Fix, outcome.Thrown));
        Assert.DoesNotContain(DevCheckHandler.Raw, JsonSerializer.Serialize(outcome, DevJson.Wire), StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_internal_failure_a_handler_returns_is_answered_without_its_words()
    {
        using var sink = new RecordingSink();

        await Build(sink).SendAsync(new DevForward(), Ada, Ct);

        var outcome = Assert.Single(sink.Traces, t => t.Operation == "probe.dev_forward").Outcome;
        Assert.Equal((DevStatus.Failed, LeveeErrors.Internal, null, null, null, null),
            (outcome.Status, outcome.ErrorCode, outcome.Rule, outcome.Fix, outcome.Message, outcome.Thrown));
    }

    [Fact]
    public async Task A_send_from_a_handler_is_a_call_of_its_own_and_each_statement_is_the_calls_that_ran_it()
    {
        using var sink = new RecordingSink();

        await Build(sink).SendAsync(new DevOuter("select 'ada@acme.test', 42", DevOuter.Plain), Ada, Ct);

        var traces = sink.Traces.ToList();
        Assert.Equal(2, traces.Count);
        var outer = Assert.Single(traces, t => t.Operation == "probe.dev_outer");
        var inner = Assert.Single(traces, t => t.Operation == "probe.echo");
        Assert.NotEqual(outer.CallId, inner.CallId);
        Assert.Equal(outer.CallId, inner.ParentCallId);
        Assert.Null(outer.ParentCallId);
        Assert.Null(inner.LinkedCallId);
        Assert.Equal(("operation", DevCallKind.Query), (inner.Entry, inner.Kind));
        var statement = Assert.Single(outer.Sql);
        Assert.Equal(("select ?, ?", 3), (statement.Text, statement.Rows));
        Assert.Empty(inner.Sql);
    }

    [Fact]
    public async Task A_jobs_attempt_is_one_record_from_its_worker_to_its_end_its_dispatch_in_it()
    {
        using var sink = new RecordingSink();
        using var spans = Traced.Start();
        var (traced, attempt) = Attempt(sink);

        using (DevCapture.Enter(traced))
        {
            DevOuterHandler.Npgsql.StartActivity("postgres")?.SetTag("db.query.text", "select 1").Stop();
            // Who it runs as is never told the run here, as a discard's path never tells it: the call it dispatches says.
            await Build(sink).SendJsonAsync(Entry.Job, "probe.dev_outer", Outer("select 2"), Ada, pinned: null, default, new JobRun { Attempt = attempt }, Ct);
        }
        traced.EndRun(DevRunEnding.Completed);

        var record = Assert.Single(sink.Traces, t => t.Operation == "probe.dev_outer");
        Assert.Equal((traced.CallId, "enqueuer", DevCallKind.Job), (record.CallId, record.LinkedCallId, record.Kind));
        // Its scope the one the call ran in: a platform operation's, none.
        Assert.Equal(new DevPrincipal("ada", DevPrincipalKind.Member, null), record.Principal);
        Assert.Equal(spans.Span("probe.dev_outer").SpanId.ToHexString(), record.SpanId);
        Assert.Equal(["select ?", "select ?"], record.Sql.Select(s => s.Text));
        Assert.Contains(record.Steps, s => s.Name == DevStepName.Handler);
        Assert.Equal(DevStatus.Ok, record.Outcome.Status);
    }

    [Fact]
    public void Each_statement_names_the_login_its_data_source_signs_in_as_and_none_where_Levee_didnt_build_it()
    {
        var (notes, reports) = ($"notes-{Guid.NewGuid():N}", $"reports-{Guid.NewGuid():N}");
        DevStatements.Named(notes, "notes_app");
        DevStatements.Named(reports, "notes_jobs");
        using var sink = new RecordingSink();
        var (traced, _) = Attempt(sink);

        using (DevCapture.Enter(traced))
        {
            DevOuterHandler.Npgsql.StartActivity("postgres")?.SetTag("db.query.text", "select 1").SetTag("db.npgsql.data_source", notes).Stop();
            DevOuterHandler.Npgsql.StartActivity("postgres")?.SetTag("db.query.text", "select 2").SetTag("db.npgsql.data_source", reports).Stop();
            DevOuterHandler.Npgsql.StartActivity("postgres")?.SetTag("db.query.text", "select 3").SetTag("db.npgsql.data_source", "Host=db;Username=notes_app").Stop();
            DevOuterHandler.Npgsql.StartActivity("postgres")?.SetTag("db.query.text", "select 4").Stop();
        }
        traced.EndRun(DevRunEnding.Completed);

        Assert.Equal(["notes_app", "notes_jobs", null, null], Assert.Single(sink.Traces).Sql.Select(s => s.Role));
    }

    [Fact]
    public void Two_data_sources_of_one_name_signing_in_as_different_logins_name_neither()
    {
        var pool = $"pool-{Guid.NewGuid():N}";
        DevStatements.Named(pool, "notes_app");
        DevStatements.Named(pool, "notes_app");
        Assert.Equal("notes_app", DevStatements.RoleOf(pool));

        DevStatements.Named(pool, "notes_jobs");
        DevStatements.Named(pool, "notes_app");

        Assert.Null(DevStatements.RoleOf(pool));
    }

    [Fact]
    public async Task An_attempt_that_fails_after_its_call_ended_ok_ends_as_its_worker_told_the_queue()
    {
        using var sink = new RecordingSink();
        var (traced, attempt) = Attempt(sink);

        using (DevCapture.Enter(traced))
        {
            await Build(sink).SendJsonAsync(Entry.Job, "probe.dev_outer", Outer("select 2"), Ada, pinned: null, default, new JobRun { Attempt = attempt }, Ct);
        }
        // Its end not kept: the queue was told it failed, to be tried again.
        traced.EndRun(DevRunEnding.Failed, LeveeErrors.Cancelled);

        Assert.Equal(new DevOutcome(DevStatus.Failed, LeveeErrors.Cancelled, null, null, null), Assert.Single(sink.Traces, t => t.Operation == "probe.dev_outer").Outcome);
    }

    [Fact]
    public async Task An_attempt_its_calls_refusal_ended_says_the_refusal()
    {
        var outcome = await RefusedAsync(DevRunEnding.Completed);

        Assert.Equal((DevStatus.Refused, "access.tenant", "access policy Levee.Tests.TestAccess"), (outcome.Status, outcome.ErrorCode, outcome.Rule));
    }

    [Fact]
    public async Task An_attempt_put_back_after_its_calls_refusal_is_no_refusal_yet()
    {
        var outcome = await RefusedAsync(DevRunEnding.Snoozed);

        Assert.Equal(new DevOutcome(DevStatus.Ok, null, null, null, null), outcome);
    }

    /// <summary>An attempt whose call is refused, ended as its worker told the queue: done once its discard was delivered, put back where it was unavailable.</summary>
    private static async Task<DevOutcome> RefusedAsync(DevRunEnding ending)
    {
        using var sink = new RecordingSink();
        var (traced, attempt) = Attempt(sink, "probe.remember");
        var input = JsonSerializer.SerializeToElement(new Remember("globex", "milk", Pin), LeveeJson.Options);

        using (DevCapture.Enter(traced))
        {
            await Build(sink).SendJsonAsync(Entry.Job, "probe.remember", input, Ada, pinned: null, default, new JobRun { Attempt = attempt }, Ct);
        }
        traced.EndRun(ending);

        return Assert.Single(sink.Traces, t => t.Operation == "probe.remember").Outcome;
    }

    [Fact]
    public async Task An_attempt_whose_operation_threw_records_the_type_it_threw_as_the_queue_was_told_it_failed()
    {
        using var sink = new RecordingSink();
        var (traced, attempt) = Attempt(sink, "probe.dev_check");
        var input = JsonSerializer.SerializeToElement(new DevCheck(Check: false), LeveeJson.Options);

        using (DevCapture.Enter(traced))
        {
            await Build(sink).SendJsonAsync(Entry.Job, "probe.dev_check", input, Ada, pinned: null, default, new JobRun { Attempt = attempt }, Ct);
        }
        traced.EndRun(DevRunEnding.Failed, LeveeErrors.Internal);

        var record = Assert.Single(sink.Traces, t => t.Operation == "probe.dev_check");
        Assert.Equal((DevCallKind.Job, LeveeErrors.Internal, "System.InvalidOperationException"), (record.Kind, record.Outcome.ErrorCode, record.Outcome.Thrown));
        // What the collector joins its row's error by: the job and attempt, never a trace id that can be absent or shared.
        Assert.Equal(new DevJobRun("127.0.0.1:5432/app", 42, 3), record.Job);
    }

    private static (DevCapture Traced, DevAttempt Attempt) Attempt(RecordingSink sink, string operation = "probe.dev_outer")
    {
        var traced = DevCapture.Run(sink, DevCallKind.Job, operation, "job", principal: null, scope: "acme", DateTimeOffset.UtcNow, linked: "enqueuer", new DevJobRun("127.0.0.1:5432/app", 42, 3))!;
        return (traced, new DevAttempt(traced));
    }

    private static JsonElement Outer(string statement) => JsonSerializer.SerializeToElement(new DevOuter(statement, DevOuter.Plain), LeveeJson.Options);

    [Fact]
    public async Task A_statement_is_the_calls_it_started_in_wherever_it_stops()
    {
        using var sink = new RecordingSink();

        await Build(sink).SendAsync(new DevOuter("select 1", DevOuter.Across), Ada, Ct);

        var outer = Assert.Single(sink.Traces, t => t.Operation == "probe.dev_outer");
        var inner = Assert.Single(sink.Traces, t => t.Operation == "probe.dev_inner");
        Assert.Equal("select ?", Assert.Single(outer.Sql).Text);
        Assert.Empty(inner.Sql);
    }

    [Fact]
    public async Task A_statement_that_stops_after_its_call_ended_is_no_calls()
    {
        using var sink = new RecordingSink();

        await Build(sink).SendAsync(new DevOuter("select 1", DevOuter.Late), Ada, Ct);
        DevOuterHandler.Stop(DevOuter.Late);

        Assert.Empty(Assert.Single(sink.Traces).Sql);
    }

    [Fact]
    public async Task A_statement_that_cant_be_stripped_keeps_its_place_and_time_without_its_text()
    {
        using var sink = new RecordingSink();

        await Build(sink).SendAsync(new DevOuter("set application_name to private_sentinel", DevOuter.Plain), Ada, Ct);

        var statement = Assert.Single(Assert.Single(sink.Traces, t => t.Operation == "probe.dev_outer").Sql);
        Assert.Null(statement.Text);
        Assert.True(statement.DurationMs >= 0);
    }

    [Fact]
    public async Task Without_a_sink_nothing_is_captured_and_no_call_is_current()
    {
        var seen = new DevOuter($"select '{Guid.NewGuid():N}'", DevOuter.Plain);

        await Build(sink: null).SendAsync(seen, Ada, Ct);

        Assert.True(DevOuterHandler.Seen.TryGetValue(seen.Statement, out var current));
        Assert.Null(current);
    }

    // Each kind is one a capture is made as (DevCapture.Start, a worker's Run): no record says a kind nothing makes.
    [Fact]
    public void A_calls_kind_is_one_something_is_recorded_as() =>
        Assert.Equal(["operation", "query", "job", "inbound"], Enum.GetValues<DevCallKind>().Select(k => JsonSerializer.Serialize(k, DevJson.Wire).Trim('"')));

    [Fact]
    public async Task Capture_lives_as_long_as_a_sink_does()
    {
        Assert.False(DevCapture.On);
        var first = new RecordingSink();
        var second = new RecordingSink();
        Assert.True(DevCapture.On);
        Assert.True(DevOuterHandler.Npgsql.HasListeners());

        first.Dispose();
        Assert.True(DevCapture.On);
        second.Dispose();

        Assert.False(DevCapture.On);
        Assert.False(DevOuterHandler.Npgsql.HasListeners());
        Assert.Null(DevCapture.Current);
        await Task.CompletedTask;
    }

    [Fact]
    public async Task A_sink_made_as_the_last_one_goes_keeps_SQL_listened_for()
    {
        for (var i = 0; i < 5000; i++)
        {
            var last = new RecordingSink();
            RecordingSink? next = null;
            using var together = new Barrier(2);
            await Task.WhenAll(
                Task.Run(() =>
                {
                    together.SignalAndWait(Ct);
                    last.Dispose();
                }, Ct),
                Task.Run(() =>
                {
                    together.SignalAndWait(Ct);
                    next = new RecordingSink();
                }, Ct));
            var listened = DevOuterHandler.Npgsql.HasListeners();
            next!.Dispose();
            Assert.True(listened, $"A sink lived and nothing listened for its SQL, on try {i}.");
        }
    }

    /// <summary>
    /// The cost of reading Npgsql's spans, written down: while a captured call runs, a span exists because Levee asked for it,
    /// and another listener of the source is told of it, raw text and all, though Levee never asks for it to be recorded.
    /// </summary>
    [Fact]
    public async Task Another_listener_of_Npgsql_is_told_of_the_span_Levee_asked_for_unrecorded()
    {
        using var sink = new RecordingSink();
        var sentinel = $"private_{Guid.NewGuid():N}";
        var told = new ConcurrentQueue<(string? Text, bool Recorded)>();
        using var root = new Activity(nameof(Another_listener_of_Npgsql_is_told_of_the_span_Levee_asked_for_unrecorded)).Start();
        using var other = new ActivityListener
        {
            ShouldListenTo = source => source.Name == "Npgsql",
            Sample = static (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.None,
            ActivityStopped = span =>
            {
                if (span.TraceId == root.TraceId)
                {
                    told.Enqueue((span.GetTagItem("db.query.text") as string, span.Recorded));
                }
            },
        };
        ActivitySource.AddActivityListener(other);

        await Build(sink).SendAsync(new DevOuter($"select '{sentinel}'", DevOuter.Plain), Ada, Ct);

        var (text, recorded) = Assert.Single(told, t => t.Text?.Contains(sentinel, StringComparison.Ordinal) == true);
        Assert.False(recorded);
        Assert.Equal("select ?", Assert.Single(Assert.Single(sink.Traces, t => t.Operation == "probe.dev_outer").Sql).Text);
        _ = text;
    }
}

/// <summary>The platform's back office, recorded as an operator and declared the platform's client.</summary>
[SignedIn(Levee.Caller.Platform)]
public sealed record BackOffice(string Subject, IReadOnlySet<string> Access) : Principal(Subject), IAccessLimitedPrincipal
{
    public override SubjectKind Kind => SubjectKind.Operator;
}

internal sealed class RecordingSink : DevSink, IDisposable
{
    public ConcurrentQueue<DevTrace> Traces { get; } = new();

    public ConcurrentQueue<DevSend> Sends { get; } = new();

    public override void Offer(DevTrace trace) => Traces.Enqueue(trace);

    public override void Offer(DevSend send) => Sends.Enqueue(send);

    public void Dispose() => Release();
}

/// <summary>Runs <see cref="Statement"/> as Npgsql would trace it, and sends a read: plainly, or stopping its span elsewhere.</summary>
[Operation("probe.dev_outer", "member", Platform = true)]
public sealed record DevOuter(string Statement, string How) : IOperation<Unit>
{
    public const string Plain = "plain";

    /// <summary>The span stopped by the read it sends.</summary>
    public const string Across = "across";

    /// <summary>The span left running past the call: the test stops it.</summary>
    public const string Late = "late";
}

[Operation("probe.dev_inner", "member", Platform = true)]
public sealed record DevInner(string Key) : IOperation<Unit>;

[Operation("probe.dev_check", "member", Platform = true)]
public sealed record DevCheck(bool Check) : IOperation<Unit>;

/// <summary>Returns the bug of a read it sends as its own failure, in words of its own.</summary>
[Operation("probe.dev_forward", "member", Platform = true)]
public sealed record DevForward : IOperation<Unit>;

internal sealed class DevForwardHandler(Dispatcher dispatcher) : IOperationHandler<DevForward, Unit>
{
    public async Task<Result<Unit>> HandleAsync(DevForward operation, OperationContext context, CancellationToken ct)
    {
        var failed = await dispatcher.SendAsync(new DevCheck(Check: false), context.Principal, ct);
        return failed.IsSuccess ? Unit.Value : failed.Error with { Message = DevCheckHandler.Raw };
    }
}

internal sealed class DevOuterHandler(Dispatcher dispatcher) : IOperationHandler<DevOuter, Unit>
{
    internal static readonly ActivitySource Npgsql = new("Npgsql");

    internal static readonly ConcurrentDictionary<string, DevCapture?> Seen = new();

    private static readonly ConcurrentDictionary<string, Activity> Running = new();

    public static void Stop(string key)
    {
        if (Running.TryRemove(key, out var span))
        {
            span.Stop();
        }
    }

    public async Task<Result<Unit>> HandleAsync(DevOuter operation, OperationContext context, CancellationToken ct)
    {
        Seen[operation.Statement] = DevCapture.Current;
        var span = Npgsql.StartActivity("postgres");
        span?.SetTag("db.query.text", operation.Statement);
        span?.SetTag("db.npgsql.rows", 3);
        if (operation.How == DevOuter.Plain)
        {
            span?.Stop();
            var echoed = await dispatcher.SendAsync(new Echo("hi"), context.Principal, ct);
            return echoed.IsSuccess ? Unit.Value : echoed.Error;
        }
        if (span is not null)
        {
            Running[operation.How] = span;
        }
        if (operation.How == DevOuter.Across)
        {
            var inner = await dispatcher.SendAsync(new DevInner(operation.How), context.Principal, ct);
            return inner.IsSuccess ? Unit.Value : inner.Error;
        }
        return Unit.Value;
    }
}

internal sealed class DevInnerHandler : IOperationHandler<DevInner, Unit>
{
    public Task<Result<Unit>> HandleAsync(DevInner operation, OperationContext context, CancellationToken ct)
    {
        DevOuterHandler.Stop(operation.Key);
        return Task.FromResult<Result<Unit>>(Unit.Value);
    }
}

internal sealed class DevCheckHandler : IOperationHandler<DevCheck, Unit>
{
    internal const string Filled = "\"ada@acme.test\"";

    internal const string Raw = "the vendor said ada@acme.test owes 12";

    public Task<Result<Unit>> HandleAsync(DevCheck operation, OperationContext context, CancellationToken ct) =>
        throw new InvalidOperationException(operation.Check ? PrincipalChecks.BlankSubject.Format(Filled) : Raw);
}
