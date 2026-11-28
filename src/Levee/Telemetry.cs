using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Reflection;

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

    /// <summary>The name of Levee's meter: <c>levee.operation.duration</c>, in seconds, by operation and outcome.</summary>
    public const string MeterName = "Levee";
}

/// <summary>How a call reached the dispatcher.</summary>
internal enum Call
{
    /// <summary>An operation sent, by a client, the host or a job: it answers once.</summary>
    Send,

    /// <summary>A subscription opened: scoped, authorized and admitted before it streams.</summary>
    Open,

    /// <summary>A stream checked again while it runs: whether its caller may still read it.</summary>
    Recheck,
}

/// <summary>Who refused a call before its handler: the app's two hooks, each a decision of its own.</summary>
internal enum Refuser
{
    AccessPolicy,
    Admission,
}

/// <summary>How a call's transaction ended, as far as the store confirmed it.</summary>
internal enum TransactionOutcome
{
    Committed,
    RolledBack,

    /// <summary>The COMMIT was sent and its answer lost: it may have committed. Never guessed either way.</summary>
    Unknown,
}

/// <summary>A refusal before the handler: by which hook, and which of the app's types. What it answered is the observation's error.</summary>
internal sealed record Refusal(Refuser By, Type Refuser);

/// <summary>
/// What the dispatcher saw of one call, from its start to how it ended: who refused it, whether its handler ran, what its
/// transaction confirmed. Its span and its metric are written from this alone, as it ends, so another reader of how calls
/// end (product analytics) reads the same record rather than the dispatcher.
/// </summary>
internal sealed class Observation : IDisposable
{
    private readonly Activity? _activity;
    private readonly OperationCatalog _catalog;
    private readonly TimeProvider _time;
    private readonly long _started;
    private bool _ended;

    private Observation(Call call, OperationDescriptor operation, Principal? principal, OperationCatalog catalog, TimeProvider time, Activity? activity)
    {
        Call = call;
        Operation = operation;
        Principal = principal;
        _catalog = catalog;
        _time = time;
        _activity = activity;
        _started = time.GetTimestamp();
    }

    /// <summary>
    /// A span for the call, a child of whatever is current. <paramref name="enqueuedBy"/>, for a job, is the span that
    /// enqueued it, linked rather than made the parent: see <see cref="Telemetry.Links"/>.
    /// </summary>
    public static Observation Start(Call call, OperationDescriptor operation, Principal? principal, OperationCatalog catalog, TimeProvider time,
        ActivityContext enqueuedBy = default)
    {
        var activity = Dispatcher.Source.StartActivity(call == Call.Recheck ? $"{operation.Name} recheck" : operation.Name, ActivityKind.Internal,
            parentContext: default, links: Telemetry.Links(enqueuedBy));
        activity?.SetTag(Telemetry.Tag.Operation, operation.Name);
        activity?.SetTag(Telemetry.Tag.Call, Telemetry.Name(call));
        return new Observation(call, operation, principal, catalog, time, activity);
    }

    public Call Call { get; }

    public OperationDescriptor Operation { get; }

    /// <summary>Who called: for a reader that may name them. Never a span's or a metric's attribute.</summary>
    public Principal? Principal { get; }

    public WorkScope? Scope { get; private set; }

    public Refusal? Refusal { get; private set; }

    public bool HandlerRan { get; private set; }

    public IdempotencyClaim? Claim { get; private set; }

    /// <summary>Null while no transaction opened; rolled back from its opening until the store confirms otherwise.</summary>
    public TransactionOutcome? Transaction { get; private set; }

    public Error? Error { get; private set; }

    public void Scoped(WorkScope scope) => Scope = scope;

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

    public void Began() => Transaction = TransactionOutcome.RolledBack;

    public void Ran() => HandlerRan = true;

    public void Committed() => Transaction = TransactionOutcome.Committed;

    public void CommitUnconfirmed() => Transaction = TransactionOutcome.Unknown;

    /// <summary>How the call ended: null when it succeeded. Told once; the span stays open until the observation is disposed.</summary>
    public void End(Error? error)
    {
        if (_ended)
        {
            return;
        }
        _ended = true;
        Error = error;
        Telemetry.Record(this, _activity, _catalog, _time.GetElapsedTime(_started));
    }

    public void Dispose() => _activity?.Dispose();
}

/// <summary>
/// Levee's spans and metric, written from an <see cref="Observation"/>. Attributes follow OpenTelemetry's conventions where
/// one exists (<c>error.type</c>, durations in seconds) and are Levee's own (<c>levee.*</c>) for the rest. A metric's
/// attributes are bounded: an operation's name and its codes come from the catalog, and no subject, scope key or id is ever
/// one.
/// </summary>
internal static class Telemetry
{
    internal static readonly string? Version = typeof(Telemetry).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
        .Split('+')[0];

    private static readonly Meter Meter = new(LeveeTelemetry.MeterName, Version);

    private const string DurationName = "levee.operation.duration";

    // OpenTelemetry's advised boundaries for a request's duration, in seconds, as ASP.NET Core's own histograms use.
    private static readonly Histogram<double> Duration = Meter.CreateHistogram(DurationName, "s",
        "How long a call to an operation took, from its dispatch to its outcome, by how it ended.",
        advice: new InstrumentAdvice<double> { HistogramBucketBoundaries = [0.005, 0.01, 0.025, 0.05, 0.075, 0.1, 0.25, 0.5, 0.75, 1, 2.5, 5, 7.5, 10] });

    /// <summary>OpenTelemetry's value for an attribute outside its known set: a code no catalog declares.</summary>
    internal const string Other = "_OTHER";

    internal static class Tag
    {
        internal const string Operation = "levee.operation";
        internal const string Call = "levee.call";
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
    }

    /// <summary>
    /// A job's span links to the one that enqueued it, as OpenTelemetry's messaging conventions do by default, rather than
    /// taking it as its parent: a job runs at least once and maybe long after, each attempt in the worker's own context, and
    /// as the enqueuer's children every retry would stretch a trace that ended when its request did.
    /// </summary>
    internal static IEnumerable<ActivityLink>? Links(ActivityContext enqueuedBy) => enqueuedBy == default ? null : [new ActivityLink(enqueuedBy)];

    internal static void Record(Observation observed, Activity? activity, OperationCatalog catalog, TimeSpan elapsed)
    {
        var error = observed.Error;
        var bug = error is { Kind: ErrorKind.Internal };
        var tags = new TagList
        {
            { Tag.Operation, observed.Operation.Name },
            { Tag.Call, Name(observed.Call) },
        };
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
        Duration.Record(elapsed.TotalSeconds, tags);
        if (activity is null)
        {
            return;
        }
        if (observed.Scope is { } scope)
        {
            activity.SetTag(Tag.ScopeKind, scope.Platform ? "platform" : scope.Unscoped ? "unscoped" : "scoped");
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
    private static string Bounded(string code, OperationDescriptor operation, OperationCatalog catalog) =>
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
}
