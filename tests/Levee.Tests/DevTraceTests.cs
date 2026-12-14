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
    public async Task Any_other_bug_is_answered_in_Levees_words_never_the_exceptions()
    {
        using var sink = new RecordingSink();

        await Build(sink).SendAsync(new DevCheck(Check: false), Ada, Ct);

        var outcome = Assert.Single(sink.Traces).Outcome;
        Assert.Equal((DevStatus.Failed, LeveeErrors.Internal, null, null), (outcome.Status, outcome.ErrorCode, outcome.Rule, outcome.Fix));
        Assert.DoesNotContain(DevCheckHandler.Raw, JsonSerializer.Serialize(outcome, DevJson.Wire), StringComparison.Ordinal);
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
