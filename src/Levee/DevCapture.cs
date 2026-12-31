using System.Diagnostics;
using System.Reflection;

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

    private static readonly Lock Sinks = new();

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
    // A run's (Run) record is its runner's, which tells the queue how it ended (EndRun): a call dispatched into it (Joined)
    // adds who it ran as, its span, its steps and how it ended, the detail of the runner's word where the two agree.
    private readonly bool _run;
    private DevOutcome? _dispatched;
    private DevOutcome? _settled;

    private DevCapture(DevSink sink, bool run, string operation, DevCallKind kind, string entry, DevPrincipal principal, DateTimeOffset at,
        string? traceId, string? spanId)
    {
        _sink = sink;
        _run = run;
        _started = Stopwatch.GetTimestamp();
        CallId = DevShapes.NewId();
        Operation = operation;
        Kind = kind;
        Entry = entry;
        _principal = principal;
        StartedAt = at;
        TraceId = traceId;
        SpanId = spanId;
        ParentCallId = Ambient.Value is { _ended: false } outer ? outer.CallId : null;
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
        // One count and the listener with it: a sink made as the last is disposed would otherwise find the listener
        // still there, and then lose it to that disposal.
        lock (Sinks)
        {
            if (Interlocked.Increment(ref _live) == 1)
            {
                DevStatements.Listen();
            }
        }
    }

    /// <summary>A sink was disposed: with the last, nothing is listened for and no call is looked for.</summary>
    public static void Let()
    {
        lock (Sinks)
        {
            if (Interlocked.Decrement(ref _live) == 0)
            {
                DevStatements.Stop();
            }
        }
    }

    /// <summary>A capture of a dispatched call, or none: no sink, or a stream's recheck, which is no call a caller made.</summary>
    public static DevCapture? Start(DevSink? sink, Call call, OperationDescriptor operation, Principal? principal, Entry entry, DateTimeOffset at,
        string? traceId, Activity? activity)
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
        return new DevCapture(sink, run: false, operation.Name, kind, delivery ? "inbound" : EventFacts.Name(entry), PrincipalOf(principal), at, traceId,
            activity?.SpanId.ToHexString());
    }

    /// <summary>
    /// A capture of a run, from its worker's first look at it (a job's, a process's or an inbound delivery's attempt): the call
    /// a job's attempt dispatches is recorded into it (<see cref="DevAttempt"/>), and <see cref="EndRun"/> alone ends it.
    /// </summary>
    public static DevCapture? Run(DevSink? sink, DevCallKind kind, string name, string entry, Principal? principal, string? scope, DateTimeOffset at,
        string? linked = null, DevJobRun? job = null)
    {
        if (sink is null)
        {
            return null;
        }
        var activity = Activity.Current;
        return new DevCapture(sink, run: true, name, kind, entry, PrincipalOf(principal) with { Scope = scope }, at, activity?.TraceId.ToHexString(),
            activity?.SpanId.ToHexString())
        {
            LinkedCallId = linked,
            Job = job,
        };
    }

    public string CallId { get; }

    /// <summary>The call that enqueued this one, for a job's attempt (or a process's): linked to, never a child of.</summary>
    public string? LinkedCallId { get; set; }

    /// <summary>The call running where this one was dispatched from, if any.</summary>
    public string? ParentCallId { get; }

    /// <summary>For a job's attempt (or a process's), which job and attempt it is: the one key its row's errors are joined by.</summary>
    public DevJobRun? Job { get; init; }

    public string Operation { get; private set; }

    public DevCallKind Kind { get; }

    public string Entry { get; }

    public DateTimeOffset StartedAt { get; }

    public string? TraceId { get; private set; }

    public string? SpanId { get; private set; }

    /// <summary>
    /// A job's attempt's run, the call it dispatches recorded into it from here: who that call runs as and its span, learned as
    /// it's dispatched on whichever path, the run's id, start and scope kept.
    /// </summary>
    public DevCapture Joined(Principal? principal, Activity? activity)
    {
        if (principal is not null)
        {
            _principal = Kept(PrincipalOf(principal));
        }
        if (activity is not null)
        {
            (TraceId, SpanId) = (activity.TraceId.ToHexString(), activity.SpanId.ToHexString());
        }
        return this;
    }

    /// <summary>What a run is of, once its worker has read it: an inbound delivery's source, and the partition it was accepted in.</summary>
    public void Of(string operation, string? scope)
    {
        Operation = operation;
        _principal = _principal with { Scope = scope };
    }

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

    /// <summary>A statement this call ran, its text as <see cref="DevSqlText"/> kept it (null where it couldn't be stripped), and the role it ran as.</summary>
    public void Sql(string? text, double milliseconds, int? rows, string? role)
    {
        lock (_gate)
        {
            if (!_ended && _sql.Count < DevShapes.Statements)
            {
                _sql.Add(new DevSql(text, milliseconds, rows) { Role = role });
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
        _principal = Kept(PrincipalOf(principal));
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
            _principal = _principal with { Scope = scope.Key ?? scope.Parent, Holder = scope.Holder };
        }
        var outcome = () => DevOutcomes.Of(observed.Error, observed.Error is { } error ? code(error.Code) : null, _rule, _threw);
        if (_run)
        {
            _dispatched = outcome();
            return;
        }
        Offer(elapsed, outcome);
    }

    /// <summary>
    /// The call is over, whether or not it ended: nothing more is recorded into it, and no record is made where none was. A
    /// run's goes on past a call it dispatched, to its runner's end.
    /// </summary>
    public void Invalidate()
    {
        if (_run)
        {
            return;
        }
        lock (_gate)
        {
            _ended = true;
        }
    }

    /// <summary>How its runner settled a run in its own words, before it ended: what its record says, however it ends.</summary>
    public void Settled(DevOutcome outcome) => _settled = outcome;

    /// <summary>
    /// A run (<see cref="Run"/>) ended as its runner told the queue (<paramref name="ending"/>, with Levee's
    /// <paramref name="code"/> for it where one is known): offered once.
    /// </summary>
    public void EndRun(DevRunEnding ending, string? code = null) => Offer(Stopwatch.GetElapsedTime(_started), () => _settled ?? Outcome(ending, code));

    /// <summary>
    /// How the queue was told it ended, as its record says it, in the dispatched call's words where they're why: a run done, or
    /// ended for good, ended as its call did (a refusal whose discard was delivered is the refusal); one that failed failed as
    /// its call did where that call failed too, under the same code if the runner names one. A snooze is the run put back,
    /// whatever its call did; a failure after the call (its discard not kept) is the runner's alone.
    /// </summary>
    private DevOutcome Outcome(DevRunEnding ending, string? code) => (ending, _dispatched) switch
    {
        (DevRunEnding.Completed, { } dispatched) => dispatched,
        (DevRunEnding.Completed or DevRunEnding.Snoozed, _) => new DevOutcome(DevStatus.Ok, null, null, null, null),
        (DevRunEnding.Ended, { Status: not DevStatus.Ok } dispatched) => dispatched,
        (DevRunEnding.Ended, _) => new DevOutcome(DevStatus.Refused, code, null, null, null),
        (DevRunEnding.Failed, { Status: DevStatus.Failed } dispatched) when code is null || code == dispatched.ErrorCode => dispatched,
        (DevRunEnding.Failed, _) => new DevOutcome(DevStatus.Failed, code, null, null, null),
        (DevRunEnding.Stopped, _) => new DevOutcome(DevStatus.Failed, LeveeErrors.Cancelled, null, null, null),
        _ => throw new ArgumentOutOfRangeException(nameof(ending), ending, "A run ends as one of DevRunEnding's."),
    };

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
                steps, sql, enqueued, outcome()) { ParentCallId = ParentCallId, Job = Job });
        }
        catch (Exception)
        {
            // A record that can't be made is dropped, as one the sink can't take is.
        }
    }

    // Who called, as Levee records them; their scope and holder are the ones the call ran in, filled as it ends, never the app's
    // getters read again. Until then the holder is the one the caller holds, which a call refused before its scope keeps.
    private static DevPrincipal PrincipalOf(Principal? principal)
    {
        if (principal is null or AnonymousPrincipal)
        {
            return new DevPrincipal(null, DevPrincipalKind.Anonymous, null);
        }
        var recorded = Dispatcher.KindOf(principal);
        var kind = recorded == SubjectKind.Anonymous ? DevPrincipalKind.Anonymous
            : Guests.Confined(principal) ? DevPrincipalKind.Guest
            : Declared(principal) is { } declared ? declared
            : recorded == SubjectKind.Operator ? DevPrincipalKind.Staff
            : recorded == SubjectKind.System ? DevPrincipalKind.Platform
            // A job's, before its principal is restored: as whoever enqueued it was, a key or an agent by its words or its holder.
            : principal is JobPrincipal job ? (job.Guest ? DevPrincipalKind.Guest
                : !job.Member && (job.Access is not null || !string.IsNullOrWhiteSpace(job.Holder)) ? DevPrincipalKind.Client
                : DevPrincipalKind.Member)
            : principal is IDelegatePrincipal or IParentDelegatePrincipal ? DevPrincipalKind.Delegate
            : principal is IMemberPrincipal ? DevPrincipalKind.Member
            : principal is IScopedPrincipal or IParentScopedPrincipal ? DevPrincipalKind.Client
            : DevPrincipalKind.Member;
        return kind == DevPrincipalKind.Anonymous ? new DevPrincipal(null, kind, null)
            : new DevPrincipal(principal.Subject, kind, null) { Holder = HeldBy(principal) };
    }

    // The app's getter, read here before the dispatcher's guarded read: one that throws leaves the record without it, never the call.
    private static string? HeldBy(Principal principal)
    {
        try
        {
            return Dispatcher.HeldBy(principal);
        }
        catch (Exception)
        {
            return null;
        }
    }

    // As the app declares its principal ([SignedIn]), which outranks the kind it records (the platform's back office an operator).
    private static DevPrincipalKind? Declared(Principal principal) => principal.GetType().GetCustomAttribute<SignedInAttribute>()?.Caller switch
    {
        Caller.Client or Caller.ParentClient => DevPrincipalKind.Client,
        Caller.Platform => DevPrincipalKind.Platform,
        Caller.Delegate or Caller.ParentDelegate => DevPrincipalKind.Delegate,
        Caller.Guest => DevPrincipalKind.Guest,
        Caller.Staff or Caller.StaffDelegate => DevPrincipalKind.Staff,
        Caller.Person => DevPrincipalKind.Member,
        _ => null,
    };

    // Who a run learned it runs as, keeping the scope and holder it already knew.
    private DevPrincipal Kept(DevPrincipal learned) => learned with { Scope = _principal.Scope, Holder = _principal.Holder ?? learned.Holder };
}

/// <summary>
/// A job's attempt under a dev capture: one call, whatever it got to, its record (<see cref="Capture"/>) from its worker's
/// first look at it to what Oxbow is told, the call it dispatches recorded into it, linked to the call that enqueued the job.
/// </summary>
internal sealed class DevAttempt(DevCapture capture)
{
    public DevCapture Capture { get; } = capture;

    public string? LinkedCall => Capture.LinkedCallId;

    /// <summary>Whether a call has been recorded into it: another it dispatches is a call of its own.</summary>
    public bool Dispatched { get; set; }

    /// <summary>Levee's code for how it ended before it dispatched, where one is known (its deadline passed).</summary>
    public string? Code { get; set; }

    /// <summary>Whether its cancel's mark was read before it ran: handed back unrun, it ends cancelled, not snoozed.</summary>
    public bool Cancelled { get; set; }
}

/// <summary>What a run's worker told the queue of it: the one word its record's end is read from.</summary>
internal enum DevRunEnding
{
    /// <summary>Done: nothing of it is left to run.</summary>
    Completed,

    /// <summary>Ended for good without being done: refused, its attempts or its time spent.</summary>
    Ended,

    /// <summary>Put back to run later, no attempt spent: no failure.</summary>
    Snoozed,

    /// <summary>Failed, to be tried again while it has attempts.</summary>
    Failed,

    /// <summary>Stopped before it finished, by a cancel asked of it, the node shutting down, or a rescuer taking it over.</summary>
    Stopped,
}
