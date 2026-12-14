using System.Diagnostics;

namespace Levee;

/// <summary>
/// What one call did, kept while it runs and sent to the dev sink as it ends (<see cref="DevTrace"/>): made only where the
/// dispatcher has a sink, so a Host that isn't under <c>dotnet levee dev</c> makes none, and every place that records into it
/// does so through a null check (<c>observed.Dev?.Step(...)</c>), which skips the arguments too. What reaches it after the
/// call ended (a task its handler left running) belongs to no call and is dropped.
/// </summary>
/// <remarks>
/// A call is a dispatched operation, a job's attempt, a process's attempt or an inbound delivery's: each its own id, a retry
/// a new one. A job's attempt is linked to the call that enqueued it (<see cref="LinkedCallId"/>), never made its child.
/// </remarks>
internal sealed class DevCapture
{
    // Live sinks in the process: while there are none, code outside the dispatcher (an enqueue, a statement, a provider's
    // call) reads this field and nothing else.
    private static int _live;

    private static readonly AsyncLocal<DevCapture?> Ambient = new();

    private readonly DevSink _sink;
    private readonly long _started;
    private readonly Lock _gate = new();
    private readonly List<DevStep> _steps = [];
    private readonly List<DevSql> _sql = [];
    private readonly List<DevEnqueued> _enqueued = [];
    private DevPrincipal _principal;
    private Exception? _threw;
    private string? _rule;
    private long? _transaction;
    private volatile bool _ended;

    private DevCapture(DevSink sink, string? callId, string operation, DevCallKind kind, string entry, DevPrincipal principal, DateTimeOffset at,
        string? traceId, string? spanId)
    {
        _sink = sink;
        _started = Stopwatch.GetTimestamp();
        CallId = callId ?? DevShapes.NewId();
        Operation = operation;
        Kind = kind;
        Entry = entry;
        _principal = principal;
        StartedAt = at;
        TraceId = traceId;
        SpanId = spanId;
        // A job's attempt and the call it dispatches share an id: that's one call, not a caller and its child.
        ParentCallId = Ambient.Value is { _ended: false } outer && outer.CallId != CallId ? outer.CallId : null;
    }

    /// <summary>Whether any dev sink lives in this process: the cheap gate before anything is read or timed for a capture.</summary>
    public static bool On => Volatile.Read(ref _live) > 0;

    /// <summary>
    /// The call running here, where one is captured and hasn't ended: what a statement, an enqueue or a provider's call is
    /// recorded into. A task a call left running finds none once it has ended.
    /// </summary>
    public static DevCapture? Current => On && Ambient.Value is { _ended: false } running ? running : null;

    /// <summary>A sink was made: SQL is listened for from the first.</summary>
    public static void Hold()
    {
        if (Interlocked.Increment(ref _live) == 1)
        {
            DevStatements.Listen();
        }
    }

    /// <summary>A sink was disposed: with the last, nothing is listened for and no call is looked for.</summary>
    public static void Let()
    {
        if (Interlocked.Decrement(ref _live) == 0)
        {
            DevStatements.Stop();
        }
    }

    /// <summary>
    /// A capture of a dispatched call, or none: no sink, or a stream's recheck, which is no call a caller made. A job's attempt
    /// hands the id it was given (<paramref name="callId"/>), so the attempt and the call it dispatches are one.
    /// </summary>
    public static DevCapture? Start(DevSink? sink, Call call, OperationDescriptor operation, Principal? principal, Entry entry, DateTimeOffset at,
        string? traceId, Activity? activity, string? callId = null)
    {
        if (sink is null || call == Call.Recheck)
        {
            return null;
        }
        var delivery = principal is not null && Dispatcher.DeliveryBinding(principal) is not null;
        // A delivery's sends come by its process's run too: what it was for decides.
        var kind = delivery ? DevCallKind.Inbound
            : entry == Levee.Entry.Job ? DevCallKind.Job
            : call == Call.Open || operation.ReadOnly ? DevCallKind.Query
            : DevCallKind.Operation;
        return new DevCapture(sink, callId, operation.Name, kind, delivery ? "inbound" : EventFacts.Name(entry), PrincipalOf(principal), at, traceId,
            activity?.SpanId.ToHexString());
    }

    /// <summary>
    /// A capture of a run no single dispatch is (a process's attempt, an inbound delivery's, a job's attempt that ended before
    /// it dispatched): <see cref="EndRun"/> ends it.
    /// </summary>
    public static DevCapture? Run(DevSink? sink, DevCallKind kind, string name, string entry, Principal? principal, string? scope, DateTimeOffset at,
        string? linked = null, string? callId = null)
    {
        if (sink is null)
        {
            return null;
        }
        var activity = Activity.Current;
        return new DevCapture(sink, callId, name, kind, entry, PrincipalOf(principal) with { Scope = scope }, at, activity?.TraceId.ToHexString(),
            activity?.SpanId.ToHexString())
        {
            LinkedCallId = linked,
        };
    }

    public string CallId { get; }

    /// <summary>The call that enqueued this one, for a job's attempt (or a process's): linked to, never a child of.</summary>
    public string? LinkedCallId { get; set; }

    /// <summary>The call running where this one was dispatched from, if any.</summary>
    public string? ParentCallId { get; }

    public string Operation { get; }

    public DevCallKind Kind { get; }

    public string Entry { get; }

    public DateTimeOffset StartedAt { get; }

    public string? TraceId { get; }

    public string? SpanId { get; }

    /// <summary>
    /// Makes <paramref name="capture"/> the call running here (none, to hide an outer one from a call that isn't captured) until
    /// the returned scope is disposed; nothing while no sink lives.
    /// </summary>
    public static Entered? Enter(DevCapture? capture)
    {
        if (!On)
        {
            return null;
        }
        var before = Ambient.Value;
        Ambient.Value = capture;
        return new Entered(before);
    }

    public readonly struct Entered(DevCapture? before) : IDisposable
    {
        public void Dispose() => Ambient.Value = before;
    }

    /// <summary>Now, as a step's start is marked.</summary>
    public static long Mark() => Stopwatch.GetTimestamp();

    /// <summary>A step that began at <paramref name="since"/> (<see cref="Mark"/>) and ends now.</summary>
    public void Step(DevStepName name, long since, string? detail = null, DevProviderCall? call = null)
    {
        var now = Stopwatch.GetTimestamp();
        var step = new DevStep(name, StartedAt + Stopwatch.GetElapsedTime(_started, since), Stopwatch.GetElapsedTime(since, now).TotalMilliseconds, detail, call);
        lock (_gate)
        {
            if (!_ended && _steps.Count < DevShapes.Steps)
            {
                _steps.Add(step);
            }
        }
    }

    /// <summary>A call to a vendor's API this call made, as dev saw it: captured, let through, or refused before the network.</summary>
    public void Provider(long since, DevProviderCall call) => Step(DevStepName.Provider, since, null, call);

    /// <summary>A statement this call ran, its text as <see cref="DevSqlText"/> kept it (null where it couldn't be stripped).</summary>
    public void Sql(string? text, double milliseconds, int? rows)
    {
        lock (_gate)
        {
            if (!_ended && _sql.Count < DevShapes.Statements)
            {
                _sql.Add(new DevSql(text, milliseconds, rows));
            }
        }
    }

    /// <summary>Work this call enqueued: <c>job</c> or <c>process</c>, by its operation's or process's name.</summary>
    public void Enqueued(string kind, string name)
    {
        lock (_gate)
        {
            if (!_ended && _enqueued.Count < DevShapes.Enqueues)
            {
                _enqueued.Add(new DevEnqueued(kind, name));
            }
        }
    }

    /// <summary>Who refused the call, by what Levee knows of them: <c>access policy Acme.Policy</c>, <c>credential limits</c>, <c>admission Acme.Admit</c>.</summary>
    public void Refused(string rule) => _rule = rule;

    /// <summary>Who a run (<see cref="Run"/>) runs as, once it's known.</summary>
    public void As(Principal principal)
    {
        var scope = _principal.Scope;
        _principal = PrincipalOf(principal) with { Scope = scope };
    }

    /// <summary>What the call threw, answered as a bug: read for the check of Levee's it is, never for its text.</summary>
    public void Threw(Exception exception) => _threw ??= exception;

    /// <summary>A transaction opened: one still open before it ended rolled back as its unit was let go.</summary>
    public void TransactionOpened()
    {
        RolledBackUnended();
        _transaction = Mark();
    }

    /// <summary>The store answered how it ended: a commit step for committed or unknown (said which), a rollback otherwise; its length the transaction's.</summary>
    public void TransactionEnded(TransactionOutcome outcome)
    {
        var since = _transaction ?? Mark();
        _transaction = null;
        Step(outcome == TransactionOutcome.RolledBack ? DevStepName.Rollback : DevStepName.Commit, since, Telemetry.Name(outcome));
    }

    private void RolledBackUnended()
    {
        if (_transaction is { } open)
        {
            _transaction = null;
            Step(DevStepName.Rollback, open, Telemetry.Name(TransactionOutcome.RolledBack));
        }
    }

    /// <summary>
    /// The dispatched call ended as <paramref name="observed"/> says: its record is made and offered, once, its code as
    /// <paramref name="code"/> bounds it. Nothing here fails the call.
    /// </summary>
    public void End(Observation observed, TimeSpan elapsed, Func<string, string> code)
    {
        if (observed.Scope is { } scope)
        {
            _principal = _principal with { Scope = scope.Key ?? scope.Parent };
        }
        Offer(elapsed, () => DevOutcomes.Of(observed.Error, observed.Error is { } error ? code(error.Code) : null, _rule, _threw));
    }

    /// <summary>The call is over, whether or not it ended: nothing more is recorded into it, and no record is made where none was.</summary>
    public void Invalidate()
    {
        lock (_gate)
        {
            _ended = true;
        }
    }

    /// <summary>A run (<see cref="Run"/>) ended, as its outcome says: offered once.</summary>
    public void EndRun(DevOutcome outcome) => Offer(Stopwatch.GetElapsedTime(_started), () => outcome);

    private void Offer(TimeSpan elapsed, Func<DevOutcome> outcome)
    {
        try
        {
            RolledBackUnended();
            DevStep[] steps;
            DevSql[] sql;
            DevEnqueued[] enqueued;
            lock (_gate)
            {
                if (_ended)
                {
                    return;
                }
                _ended = true;
                steps = [.. _steps.OrderBy(s => s.At)];
                sql = [.. _sql];
                enqueued = [.. _enqueued];
            }
            _sink.Offer(new DevTrace(CallId, TraceId, SpanId, LinkedCallId, Operation, Kind, Entry, _principal, StartedAt, elapsed.TotalMilliseconds,
                steps, sql, enqueued, outcome()) { ParentCallId = ParentCallId });
        }
        catch (Exception)
        {
            // A record that can't be made is dropped, as one the sink can't take is.
        }
    }

    // Who called, as Levee records them; their scope is the one the call ran in, filled as it ends, never the app's getter read again.
    private static DevPrincipal PrincipalOf(Principal? principal)
    {
        if (principal is null or AnonymousPrincipal)
        {
            return new DevPrincipal(null, DevPrincipalKind.Anonymous, null);
        }
        var recorded = Dispatcher.KindOf(principal);
        var kind = recorded == SubjectKind.Anonymous ? DevPrincipalKind.Anonymous
            : Guests.Confined(principal) ? DevPrincipalKind.Guest
            : recorded == SubjectKind.Operator ? DevPrincipalKind.Staff
            : recorded == SubjectKind.System ? DevPrincipalKind.Platform
            : DevPrincipalKind.Member;
        return new DevPrincipal(kind == DevPrincipalKind.Anonymous ? null : principal.Subject, kind, null);
    }
}

/// <summary>
/// A job's attempt under a dev capture: its own id, which the call it dispatches takes, and the call that enqueued the job.
/// An attempt that ends before it dispatches anything (its deadline passed, its caller can't be restored) is recorded as a call
/// of its own under the same id, so every attempt is one call, whatever it got to.
/// </summary>
internal sealed class DevAttempt(string callId, string? linked)
{
    public string CallId { get; } = callId;

    public string? LinkedCall { get; } = linked;

    /// <summary>Whether a call has taken its id: then that call's record is the attempt's.</summary>
    public bool Dispatched { get; set; }

    /// <summary>Levee's code for how it ended before it dispatched, where one is known (its deadline passed).</summary>
    public string? Code { get; set; }

    /// <summary>Whether its cancel's mark was read before it ran: handed back unrun, it ends cancelled, not snoozed.</summary>
    public bool Cancelled { get; set; }
}
