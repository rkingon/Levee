using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Reflection;
using Microsoft.Extensions.Logging;

namespace Levee;

/// <summary>
/// What an app's exporter subscribes to: Levee's spans and metrics, through .NET's own <see cref="ActivitySource"/> and
/// <see cref="Meter"/>, so no OpenTelemetry package is Levee's to depend on. With OpenTelemetry's SDK:
/// <c>tracing.AddSource(LeveeTelemetry.ActivitySourceName)</c> and <c>metrics.AddMeter(LeveeTelemetry.MeterName)</c>.
/// </summary>
public static class LeveeTelemetry
{
    /// <summary>The name of <see cref="Dispatcher.Source"/>: a span for every operation sent, subscription opened and stream rechecked.</summary>
    public const string ActivitySourceName = "Levee";

    /// <summary>
    /// The name of Levee's meter: <c>levee.operation.duration</c>, in seconds, by operation, how it came and how it ended; a
    /// quota's takes, a kept read's writes and billed sends, each counted by names the app declares.
    /// </summary>
    public const string MeterName = "Levee";
}

internal enum Call
{
    Send,
    Open,
    Recheck,
}

internal enum Refuser
{
    AccessPolicy,
    Admission,
}

/// <summary>What it answered is the observation's <see cref="Observation.Error"/>, so it isn't kept twice.</summary>
internal sealed record Refusal(Refuser By, Type Refuser);

/// <summary>
/// What the dispatcher saw of one call, from its start to how it ended: who refused it, whether its handler ran, what its
/// transaction confirmed (told by the unit of work itself). Its span and its metric are written from this alone, as it ends,
/// so another reader of how calls end (product analytics) reads the same record rather than the dispatcher. What it publishes
/// is told to the app's listeners, and a listener that throws is logged, never the call's failure.
/// </summary>
internal sealed class Observation : ITransactionWitness, IDisposable
{
    private readonly AmbientOperation.Restore _outside;
    private readonly Activity? _before;
    private readonly Activity? _activity;
    private readonly OperationCatalog _catalog;
    private readonly TimeProvider _time;
    private readonly ILogger _log;
    private readonly ObservedEvents? _events;
    private readonly long _started;
    private readonly DevCapture.Entered? _captured;
    private bool _ended;

    private Observation(Call call, OperationDescriptor operation, Principal? principal, Sender? sentFrom, Entry entry, CredentialKind? credential,
        HttpArrival? http, OperationCatalog catalog, TimeProvider time, ILogger log, ObservedEvents? events, AmbientOperation.Restore outside, Activity? before,
        Activity? activity, DevSink? dev, DevCapture? attempt)
    {
        Credential = credential;
        Http = http;
        Call = call;
        Operation = operation;
        Principal = principal;
        SentFrom = sentFrom;
        Entry = entry;
        _catalog = catalog;
        _time = time;
        _log = log;
        _events = events;
        _outside = outside;
        _before = before;
        _activity = activity;
        _started = time.GetTimestamp();
        At = time.GetUtcNow();
        TraceId = (activity ?? before)?.TraceId.ToHexString();
        Dev = attempt?.Joined(principal, activity) ?? DevCapture.Start(dev, call, operation, principal, entry, At, TraceId, activity);
        // Entered even when there's none, so a call that isn't captured (a recheck) never records into the one that sent it.
        _captured = DevCapture.Enter(Dev);
    }

    /// <summary>
    /// A span for the call, a child of whatever is current. <paramref name="enqueuedBy"/>, for a job, is the span that
    /// enqueued it, linked rather than made the parent: see <see cref="Telemetry.Links"/>. From before its span starts until
    /// after it stops, no operation is current but its own handler's: a call sent from inside another's handler (an admission,
    /// a handler sending another operation) never runs as that handler's, nor is any listener told it as that handler's.
    /// <paramref name="sentFrom"/> is what sent it from inside another call, read before anything of this one ran. With
    /// <paramref name="dev"/>, what it does is captured for <c>dotnet levee dev</c> (<see cref="Dev"/>), into a job's
    /// <paramref name="attempt"/> where it's that attempt's call.
    /// </summary>
    public static Observation Start(Call call, OperationDescriptor operation, Principal? principal, Sender? sentFrom, Entry entry, CredentialKind? credential,
        HttpArrival? http, OperationCatalog catalog, TimeProvider time, ILogger log, ObservedEvents? events, ActivityContext enqueuedBy = default, DevSink? dev = null,
        DevCapture? attempt = null)
    {
        var outside = AmbientOperation.Suspend();
        var before = Activity.Current;
        var activity = Telemetry.Start(call == Call.Recheck ? $"{operation.Name} recheck" : operation.Name, Telemetry.Links(enqueuedBy), before, log);
        activity?.SetTag(Telemetry.Tag.Operation, operation.Name);
        activity?.SetTag(Telemetry.Tag.Call, Telemetry.Name(call));
        // Which third-party client acted, on a read as on a write: the audit keeps it for a write alone.
        if (activity is not null && principal is not null && StaffDelegation.ClientOf(principal) is { } client)
        {
            activity.SetTag(Telemetry.Tag.Client, client);
        }
        return new Observation(call, operation, principal, sentFrom, entry, credential, http, catalog, time, log, events, outside, before, activity, dev, attempt);
    }

    /// <summary>What it does, kept for the dev sink; null in every Host <c>dotnet levee dev</c> doesn't run.</summary>
    public DevCapture? Dev { get; }

    /// <summary>How its caller was established: as its principal says, or, for a job's or a process's run, as its enqueuer was.</summary>
    public CredentialKind? Credential { get; }

    /// <summary>The route and method it came by over HTTP, when it did.</summary>
    public HttpArrival? Http { get; }

    /// <summary>The entry point that sent it.</summary>
    public Entry Entry { get; }

    public DateTimeOffset At { get; }

    /// <summary>The trace it's in: its own span's, or what was current when Levee records none.</summary>
    public string? TraceId { get; }

    /// <summary>Whether anything reads what's observed beyond the span and metric: what's costly to keep (a read's result) is kept only then.</summary>
    public bool Drained => _events is not null;

    /// <summary>Its input, redacted, once it was read.</summary>
    public string? Input { get; set; }

    /// <summary>A read's result, redacted, kept only while <see cref="Drained"/>: a write's is in its audit record.</summary>
    public string? Result { get; set; }

    /// <summary>What a read's handler tracked: a write's commit with its audit record.</summary>
    public IReadOnlyList<TrackedEvent> Tracked { get; set; } = [];

    public Call Call { get; }

    public OperationDescriptor Operation { get; }

    /// <summary>Who called: for a reader that may name them. Never a span's or a metric's attribute.</summary>
    public Principal? Principal { get; }

    /// <summary>The handler or check that sent this call from inside another, if one did: what bounds what this one may do.</summary>
    public Sender? SentFrom { get; }

    public WorkScope? Scope { get; private set; }

    public Refusal? Refusal { get; private set; }

    public bool HandlerRan { get; private set; }

    public IdempotencyClaim? Claim { get; private set; }

    /// <summary>The key its handler's own sends are claimed under, once it claimed one: what they sent, which commits on its own.</summary>
    public KeyedSend? Keyed { get; set; }

    /// <summary>The claim a once-send takes in place of its caller's key, and the partition it's held to (<see cref="Dispatcher.SendOnceAsync"/>).</summary>
    public SentOnce? Once { get; set; }

    /// <summary>
    /// The partition a send is held to exactly, refused before its handler runs anywhere else (<see cref="Dispatcher.SendScopedAsync"/>);
    /// what that handler sends is held to it through <see cref="OperationContext.HeldTo"/>.
    /// </summary>
    public string? Within { get; set; }

    /// <summary>With <see cref="Within"/>, the partition's whole scope too: refused where it would hold a holder or reach every holder's rows.</summary>
    public bool Whole { get; set; }

    /// <summary>Null while no transaction opened; rolled back from its opening until the store confirms otherwise.</summary>
    public TransactionOutcome? Transaction { get; private set; }

    public Error? Error { get; private set; }

    public void Scoped(WorkScope scope)
    {
        Scope = scope;
        Dev?.Step(DevStepName.Scope, DevCapture.Mark(), DevScope(scope));
    }

    private static string DevScope(WorkScope scope) =>
        $"{scope.Kind}{((scope.Key ?? scope.Parent) is { } where ? $" {where}" : "")}{(scope.ReadOnly ? ", read-only" : "")}";

    public void Refused(Refuser by, Type refuser, Error refusal)
    {
        Refusal = new Refusal(by, refuser);
        _activity?.AddEvent(new ActivityEvent(by == Refuser.AccessPolicy ? "levee.access.refused" : "levee.admission.refused", tags: new ActivityTagsCollection
        {
            [by == Refuser.AccessPolicy ? Telemetry.Tag.AccessPolicy : Telemetry.Tag.Admission] = Telemetry.Name(refuser),
            [Telemetry.Tag.ErrorKind] = OneKind.Name(refusal.Kind),
            [Telemetry.Tag.ErrorCode] = refusal.Code,
        }));
    }

    public void Claimed(IdempotencyClaim claim) => Claim = claim;

    public void TransactionOpened()
    {
        Transaction = TransactionOutcome.RolledBack;
        Dev?.TransactionOpened();
    }

    public void TransactionEnded(TransactionOutcome outcome)
    {
        Transaction = outcome;
        Dev?.TransactionEnded(outcome);
    }

    public void Ran() => HandlerRan = true;

    /// <summary>The handler that sent it, if one did: told when this reads beyond what that handler's kept result is under.</summary>
    public OperationContext? SentBy { get; set; }

    /// <summary>The operation reading the subscription whose handler sent it, if one did.</summary>
    public OperationContext? ReadFrom { get; set; }

    /// <summary>
    /// Whether it was sent from inside a call (a handler, a check, or a task either left running), which may hold a connection
    /// and a transaction it can't let go of while it waits: so it never waits on another caller's fill of a kept read.
    /// </summary>
    public bool InCall { get; set; }

    /// <summary>The call whose admission sent it, if one did: told when this reads beyond what that call's kept result is under.</summary>
    public OperationContext? AdmittedFor { get; set; }

    /// <summary>The call its result is part of, as <see cref="OperationContext.PartOf"/>.</summary>
    public OperationContext? PartOf => SentBy ?? ReadFrom ?? AdmittedFor;

    /// <summary>Whether a read kept across scopes is filling where it runs: it's one, or one sent it, however many sends up.</summary>
    public bool UnderSharedFill => Operation.Cached?.AcrossScopes == true || SentBy?.AcrossScopesFill is not null;

    /// <summary>Who it was sent for, read as it was sent: a delivery's caller holds what it sends to itself (<see cref="AmbientOperation.Caller"/>).</summary>
    public (Principal Principal, string Name)? Caller { get; set; }

    /// <summary>A [Cached] read's: whether a kept result answered it. Null for a read nothing keeps.</summary>
    public bool? CacheHit { get; private set; }

    public void ReadCache(bool hit) => CacheHit = hit;

    /// <summary>
    /// How the call ended: null when it succeeded. Told once, after every decision the call makes on it; the span stays open
    /// until the observation is disposed.
    /// </summary>
    public void End(Error? error)
    {
        if (_ended)
        {
            return;
        }
        _ended = true;
        Error = error;
        var elapsed = _time.GetElapsedTime(_started);
        Telemetry.Record(this, _activity, _catalog, elapsed, _log);
        Dev?.End(this, elapsed, code => Telemetry.Bounded(code, Operation, _catalog));
        if (_events is not null)
        {
            try
            {
                foreach (var each in ObservedFacts.Of(this, elapsed, _events.AppVersion))
                {
                    _events.Publish(each);
                }
            }
            catch (Exception e)
            {
                Telemetry.ObservedFailed(_log, e, Operation.Name);
            }
        }
    }

    public void Dispose()
    {
        try
        {
            Telemetry.Stop(_activity, _before, _log);
        }
        finally
        {
            Dev?.Invalidate();
            _captured?.Dispose();
            _outside.Dispose();
        }
    }
}

/// <summary>
/// Levee's spans and metric, written from an <see cref="Observation"/>. Attributes follow OpenTelemetry's conventions where
/// one exists (<c>error.type</c>, durations in seconds) and are Levee's own (<c>levee.*</c>) for the rest. A metric's
/// attributes are bounded: an operation's name and its codes come from the catalog, and no subject, scope key or id is ever
/// one.
/// </summary>
internal static partial class Telemetry
{
    /// <summary>
    /// Levee's version, which its source and meter carry. Its own type, so that what <see cref="Dispatcher.Source"/> needs to be
    /// made is nothing a listener is told of.
    /// </summary>
    internal static class Version
    {
        internal static readonly string? Of = typeof(Version).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            .Split('+')[0];
    }

    // A module's instruments go on it too: one meter holds every one of Levee's.
    internal static readonly Meter Meter = new(LeveeTelemetry.MeterName, Version.Of);

    private const string DurationName = "levee.operation.duration";

    private static Histogram<double>? _duration;

    /// <summary>
    /// Made at the first measurement, not with the type: publishing it tells the app's listeners, and one that throws is
    /// logged and that measurement skipped, never a failure of the type every call needs.
    /// </summary>
    private static Histogram<double>? Duration(ILogger log, string span)
    {
        if (Volatile.Read(ref _duration) is { } made)
        {
            return made;
        }
        try
        {
            // OpenTelemetry's advised boundaries for a request's duration, in seconds, as ASP.NET Core's own histograms use.
            var created = Meter.CreateHistogram(DurationName, "s", "How long a call to an operation took, from its dispatch to its outcome, by how it ended.",
                advice: new InstrumentAdvice<double> { HistogramBucketBoundaries = [0.005, 0.01, 0.025, 0.05, 0.075, 0.1, 0.25, 0.5, 0.75, 1, 2.5, 5, 7.5, 10] });
            return Interlocked.CompareExchange(ref _duration, created, null) ?? created;
        }
        catch (Exception e)
        {
            LogListenerFailed(log, e, span);
            return null;
        }
    }

    /// <summary>One measurement of how long a call took: a listener that throws is logged, and the call goes on.</summary>
    internal static void Measure(double seconds, in TagList tags, ILogger log, string span)
    {
        try
        {
            Duration(log, span)?.Record(seconds, tags);
        }
        catch (Exception e)
        {
            LogListenerFailed(log, e, span);
        }
    }

    /// <summary>OpenTelemetry's value for an attribute outside its known set: a code no catalog declares.</summary>
    internal const string Other = "_OTHER";

    internal static class Tag
    {
        internal const string Operation = "levee.operation";
        internal const string Call = "levee.call";
        internal const string Client = "levee.client";
        internal const string Entry = "levee.entry";
        internal const string ScopeKind = "levee.scope.kind";
        internal const string RefusedBy = "levee.refused_by";
        internal const string AccessPolicy = "levee.access_policy";
        internal const string Admission = "levee.admission";
        internal const string HandlerRan = "levee.handler.ran";
        internal const string IdempotencyClaim = "levee.idempotency.claim";
        internal const string Transaction = "levee.transaction.outcome";
        internal const string ErrorKind = "levee.error.kind";
        internal const string ErrorCode = "levee.error.code";
        internal const string ErrorType = "error.type";
        internal const string Process = "levee.process";
        internal const string ReadCache = "levee.read_cache";
    }

    /// <summary>
    /// A job's span links to the one that enqueued it, as OpenTelemetry's messaging conventions do by default, rather than
    /// taking it as its parent: a job runs at least once and maybe long after, each attempt in the worker's own context, and
    /// as the enqueuer's children every retry would stretch a trace that ended when its request did.
    /// </summary>
    internal static IEnumerable<ActivityLink>? Links(ActivityContext enqueuedBy) => enqueuedBy == default ? null : [new ActivityLink(enqueuedBy)];

    /// <summary>
    /// A span of Levee's, started as a child of <paramref name="before"/> (what's current). A listener told it started that
    /// throws is logged: the span started before it was told, so it's current, and the call goes on with it.
    /// </summary>
    internal static Activity? Start(string name, IEnumerable<ActivityLink>? links, Activity? before, ILogger log, ActivityKind kind = ActivityKind.Internal)
    {
        try
        {
            return Dispatcher.Source.StartActivity(name, kind, parentContext: default, links: links);
        }
        catch (Exception e)
        {
            LogListenerFailed(log, e, name);
            return Activity.Current is { } started && started != before && started.Source == Dispatcher.Source ? started : null;
        }
    }

    /// <summary>
    /// Stops <paramref name="activity"/>, and <paramref name="before"/> is current again, whatever a listener told it stopped
    /// does: one that throws is logged, and the span is no longer current even if .NET hadn't got to making it so.
    /// </summary>
    internal static void Stop(Activity? activity, Activity? before, ILogger log)
    {
        if (activity is null)
        {
            return;
        }
        try
        {
            activity.Dispose();
        }
        catch (Exception e)
        {
            LogListenerFailed(log, e, activity.DisplayName);
            if (Activity.Current == activity)
            {
                Activity.Current = before;
            }
        }
    }

    internal static void Record(Observation observed, Activity? activity, OperationCatalog catalog, TimeSpan elapsed, ILogger log)
    {
        var error = observed.Error;
        var bug = error is { Kind: ErrorKind.Internal };
        var tags = new TagList
        {
            { Tag.Operation, observed.Operation.Name },
            { Tag.Call, Name(observed.Call) },
            { Tag.Entry, EventFacts.Name(observed.Entry) },
        };
        // A miss whose handler ran is a fill: its result is what a later hit is answered.
        if (observed.CacheHit is { } kept)
        {
            tags.Add(Tag.ReadCache, kept ? "hit" : "miss");
            if (!kept)
            {
                tags.Add(Tag.HandlerRan, observed.HandlerRan);
            }
        }
        if (observed.Transaction is { } transaction)
        {
            tags.Add(Tag.Transaction, Name(transaction));
        }
        if (error is not null)
        {
            tags.Add(Tag.ErrorKind, OneKind.Name(error.Kind));
            tags.Add(Tag.ErrorCode, Bounded(error.Code, observed.Operation, catalog));
        }
        if (bug)
        {
            tags.Add(Tag.ErrorType, LeveeErrors.Internal);
        }
        // Recorded while the call's span is current, so an exemplar points at its trace.
        Measure(elapsed.TotalSeconds, tags, log, observed.Operation.Name);
        if (activity is null)
        {
            return;
        }
        if (observed.Scope is { } scope)
        {
            activity.SetTag(Tag.ScopeKind, scope.Kind);
        }
        if (observed.Refusal is { } refusal)
        {
            activity.SetTag(Tag.RefusedBy, refusal.By == Refuser.AccessPolicy ? "access_policy" : "admission");
            activity.SetTag(refusal.By == Refuser.AccessPolicy ? Tag.AccessPolicy : Tag.Admission, Name(refusal.Refuser));
        }
        if (observed.Call == Call.Send)
        {
            activity.SetTag(Tag.HandlerRan, observed.HandlerRan);
        }
        if (observed.Claim is { } claim)
        {
            activity.SetTag(Tag.IdempotencyClaim, claim switch
            {
                IdempotencyClaim.Kept => "kept",
                IdempotencyClaim.Replayed => "replayed",
                IdempotencyClaim.Mismatch => "mismatch",
                _ => "claimed",
            });
        }
        if (observed.CacheHit is { } hit)
        {
            activity.SetTag(Tag.ReadCache, hit ? "hit" : "miss");
        }
        if (observed.Transaction is { } outcome)
        {
            activity.SetTag(Tag.Transaction, Name(outcome));
        }
        if (error is not null)
        {
            activity.SetTag(Tag.ErrorKind, OneKind.Name(error.Kind));
            // A span isn't aggregated, so it keeps the code as answered, declared or not.
            activity.SetTag(Tag.ErrorCode, error.Code);
        }
        // A refusal, or any outcome the domain expects, is the call working: only a bug is an error.
        if (bug)
        {
            activity.SetTag(Tag.ErrorType, LeveeErrors.Internal);
            activity.SetStatus(ActivityStatusCode.Error);
        }
    }

    /// <summary>A code the catalog knows (the operation's, Levee's own, a declared refusal), or <see cref="Other"/>: what a metric is tagged with.</summary>
    internal static string Bounded(string code, OperationDescriptor operation, OperationCatalog catalog) =>
        operation.Declares(code) || catalog.Refusals.Contains(code, StringComparer.Ordinal) ? code : Other;

    internal static string Name(Call call) => call switch
    {
        Call.Open => "open",
        Call.Recheck => "recheck",
        _ => "send",
    };

    internal static string Name(TransactionOutcome outcome) => outcome switch
    {
        TransactionOutcome.Committed => "committed",
        TransactionOutcome.Unknown => "unknown",
        _ => "rolled_back",
    };

    internal static string Name(Type type) => type.FullName ?? type.Name;

    [LoggerMessage(Level = LogLevel.Warning, Message = "A listener of Levee's telemetry failed as it was told of {Span}; the call it observes goes on")]
    internal static partial void LogListenerFailed(ILogger logger, Exception exception, string span);

    [LoggerMessage(Level = LogLevel.Error, Message = "The product events of {Operation} couldn't be observed; the call goes on")]
    internal static partial void ObservedFailed(ILogger logger, Exception exception, string operation);

    private static Counter<long>? _rejected;

    /// <summary>Product events a drain rejected for good, by what rejected them (<paramref name="by"/>, a few values): recorded and skipped.</summary>
    internal static void Rejected(string drain, long count, string by, ILogger log)
    {
        try
        {
            var counter = Volatile.Read(ref _rejected) ?? Interlocked.CompareExchange(ref _rejected,
                Meter.CreateCounter<long>("levee.events.rejected", "{event}", "Product events a drain rejected for good: recorded in levee_event_rejected and skipped."), null) ?? _rejected;
            counter!.Add(count, new KeyValuePair<string, object?>("levee.drain", drain), new KeyValuePair<string, object?>("levee.rejected_by", by));
        }
        catch (Exception e)
        {
            LogListenerFailed(log, e, "levee.events.rejected");
        }
    }

    private static Counter<long>? _deliveries;

    /// <summary>
    /// A vendor's delivery, as the webhook answered it (accepted, duplicate, declined, unknown, unverified, unavailable) or as its
    /// processing settled it (processed, refused, failed, rejected), by its source: names the app registered, never a
    /// connection's, so the series stay few.
    /// </summary>
    internal static void Delivery(string source, string outcome, ILogger log)
    {
        try
        {
            var counter = Volatile.Read(ref _deliveries) ?? Interlocked.CompareExchange(ref _deliveries,
                Meter.CreateCounter<long>("levee.inbound.deliveries", "{delivery}", "A vendor's deliveries, by source, as each was answered or settled."), null) ?? _deliveries;
            counter!.Add(1, new KeyValuePair<string, object?>("levee.inbound.source", source), new KeyValuePair<string, object?>("levee.inbound.outcome", outcome));
        }
        catch (Exception e)
        {
            LogListenerFailed(log, e, "levee.inbound.deliveries");
        }
    }

    private static Counter<long>? _unfiltered;

    /// <summary>
    /// A verified delivery kept without its source's filter's decision, by source and why (<c>timed_out</c>, <c>threw</c>,
    /// <c>read_failed</c>, <c>unfinished</c>, <c>unreadable</c>, <c>saturated</c>): each also counted as the webhook answered it.
    /// </summary>
    internal static void Unfiltered(string source, string reason, ILogger log) =>
        Count(ref _unfiltered, "levee.inbound.unfiltered", "{delivery}", "A source's verified deliveries kept without its filter's decision, by why.", log,
            new KeyValuePair<string, object?>("levee.inbound.source", source), new KeyValuePair<string, object?>("levee.inbound.reason", reason));

    private static Counter<long>? _quotaCalls;

    /// <summary>
    /// A call's take of its quota, by the quota's declared name and the operation that took it: <c>counted</c>, <c>exceeded</c>,
    /// <c>uncounted</c> (a read let through as it declares) or <c>failed</c> (the store couldn't count it, and the call failed).
    /// </summary>
    internal static void Quota(string quota, string operation, string outcome, ILogger log) =>
        Count(ref _quotaCalls, "levee.quota.calls", "{call}", "Calls taking a quota, by how each take was decided.", log,
            new KeyValuePair<string, object?>("levee.quota", quota), new KeyValuePair<string, object?>(Tag.Operation, operation),
            new KeyValuePair<string, object?>("levee.quota.outcome", outcome));

    private static Counter<long>? _cacheWrites;

    /// <summary>A kept read's result handed to the store: <c>stored</c> where it took it, <c>failed</c> where it threw.</summary>
    internal static void CacheWrite(string operation, bool stored, ILogger log) =>
        Count(ref _cacheWrites, "levee.read_cache.writes", "{write}", "A [Cached] read's results handed to the read cache, by what the store answered.", log,
            new KeyValuePair<string, object?>(Tag.Operation, operation), new KeyValuePair<string, object?>("levee.read_cache.write", stored ? "stored" : "failed"));

    private static Counter<long>? _billedSends;

    /// <summary>
    /// A billed send's end as it's handed to its record, by the names its provider and action declare, how it ended and whether
    /// the vendor may have received it: never its connection, origin or caller.
    /// </summary>
    internal static void BilledSend(string provider, string action, BilledOutcome outcome, bool mayHaveReached, ILogger log) =>
        Count(ref _billedSends, "levee.billed.sends", "{send}", "Billed vendor sends, by provider, action, how each ended and whether the vendor may have received it.", log,
            new KeyValuePair<string, object?>("levee.provider", provider), new KeyValuePair<string, object?>("levee.provider.action", action),
            new KeyValuePair<string, object?>("levee.billed.outcome", outcome switch
            {
                BilledOutcome.Answered => "answered",
                BilledOutcome.Unsent => "unsent",
                BilledOutcome.Failed => "failed",
                _ => "unknown",
            }),
            new KeyValuePair<string, object?>("levee.billed.reached", mayHaveReached));

    private static Counter<double>? _usage;

    /// <summary>
    /// An adapter's report, by its declared meter and unit, the operation (or process) it was reported under and how that came
    /// in: never its scope, holder or subject, which grow with callers.
    /// </summary>
    internal static void Usage(string meter, string unit, string operation, string entry, decimal quantity, ILogger log)
    {
        try
        {
            var counter = Volatile.Read(ref _usage) ?? Interlocked.CompareExchange(ref _usage,
                Meter.CreateCounter<double>("levee.usage", null, "What adapters reported of each declared meter, in its unit (levee.meter.unit): sum by meter, never across them."), null) ?? _usage;
            counter!.Add((double)quantity, new KeyValuePair<string, object?>("levee.meter", meter), new KeyValuePair<string, object?>("levee.meter.unit", unit),
                new KeyValuePair<string, object?>(Tag.Operation, operation), new KeyValuePair<string, object?>(Tag.Entry, entry));
        }
        catch (Exception e)
        {
            try
            {
                LogListenerFailed(log, e, "levee.usage");
            }
            catch (Exception)
            {
            }
        }
    }

    private static Counter<long>? _unrecorded;

    /// <summary>
    /// A recorded meter's report that wasn't recorded or couldn't be confirmed (<paramref name="code"/>, Levee's own), by the
    /// dimensions <c>levee.usage</c> has: logged and counted here, so an adapter that goes on without reading its result loses nothing
    /// an operator would need. Never its quantity, scope, holder or subject, nor the error's message, which may name them.
    /// </summary>
    internal static void UsageUnrecorded(string meter, string unit, string operation, string entry, string code, ILogger log)
    {
        try
        {
            LogUsageUnrecorded(log, meter, operation, entry, code);
        }
        catch (Exception)
        {
            // A logger that throws mustn't replace the report's answer, which its caller may be discarding.
        }
        Count(ref _unrecorded, "levee.usage.unrecorded", "{report}", "Recorded meters' reports not recorded, or not confirmed recorded, by meter, unit, operation, entry and why.", log,
            new KeyValuePair<string, object?>("levee.meter", meter), new KeyValuePair<string, object?>("levee.meter.unit", unit),
            new KeyValuePair<string, object?>(Tag.Operation, operation), new KeyValuePair<string, object?>(Tag.Entry, entry),
            new KeyValuePair<string, object?>(Tag.ErrorType, code));
    }

    [LoggerMessage(Level = LogLevel.Warning,
        Message = "The meter {Meter}'s report under {Operation} ({Entry}) wasn't recorded, or couldn't be confirmed recorded ({Code}); its caller has the result")]
    private static partial void LogUsageUnrecorded(ILogger logger, string meter, string operation, string entry, string code);

    private static void Count(ref Counter<long>? counter, string name, string unit, string description, ILogger log, params ReadOnlySpan<KeyValuePair<string, object?>> tags)
    {
        try
        {
            var made = Volatile.Read(ref counter) ?? Interlocked.CompareExchange(ref counter, Meter.CreateCounter<long>(name, unit, description), null) ?? counter;
            made!.Add(1, tags);
        }
        catch (Exception e)
        {
            // Told where a call's answer is already decided (a send the vendor answered, a quota's refusal): a logger that
            // throws too mustn't replace it.
            try
            {
                LogListenerFailed(log, e, name);
            }
            catch (Exception)
            {
            }
        }
    }

    private static Counter<long>? _drainRuns;

    /// <summary>A run of a drain's committed side, by what started it: <c>scheduled</c> (its periodic job) or <c>wake</c> (a commit).</summary>
    internal static void DrainRun(string drain, string trigger, ILogger log) =>
        Count(ref _drainRuns, "levee.events.runs", "{run}", "Runs of each drain's committed side, by what started them: its schedule or a commit's wake.", log,
            new KeyValuePair<string, object?>("levee.drain", drain), new KeyValuePair<string, object?>("levee.events.trigger", trigger));

    private static Counter<long>? _coalesced;

    /// <summary>A commit's wake that started no run of its own: a run of the drain was already queued or waiting to be enqueued.</summary>
    internal static void WakeCoalesced(string drain, ILogger log) =>
        Count(ref _coalesced, "levee.events.coalesced", "{wake}", "Commits' wakes of a drain taken in by a run already queued or about to be.", log,
            new KeyValuePair<string, object?>("levee.drain", drain));

    private static Counter<long>? _dropped;

    /// <summary>Observed product events the buffer had no room for: what a crash or a slow drain cost, as a metric beside the events.dropped event.</summary>
    internal static void Dropped(string drain, long count, ILogger log)
    {
        try
        {
            var counter = Volatile.Read(ref _dropped) ?? Interlocked.CompareExchange(ref _dropped,
                Meter.CreateCounter<long>("levee.events.dropped", "{event}", "Observed product events dropped because the drain's buffer was full."), null) ?? _dropped;
            counter!.Add(count, new KeyValuePair<string, object?>("levee.drain", drain));
        }
        catch (Exception e)
        {
            LogListenerFailed(log, e, "levee.events.dropped");
        }
    }
}
