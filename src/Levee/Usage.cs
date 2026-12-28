using System.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Levee;

/// <summary>
/// A meter an adapter records usage on (<see cref="IUsage"/>): its name, the unit its quantities are in, and whether each
/// report is recorded durably. Declared on the adapter-side class that records it (an Adapter or Infrastructure project's), where
/// the vendor's units are known: the names are a bounded set the catalog lists and a metric is dimensioned by (LEVEE145).
/// </summary>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = true, Inherited = false)]
[Brief("Usage a vendor counts outside Levee.Http (a CLI's tokens, a socket's seconds of audio, a computed cost), per tenant",
    Shape = "[Meter(\"<your-area>.<your-meter>\", \"<YourUnit>\")] on the adapter-side class that reports it (Recorded = true for a durable row): a bounded name and its unit, never on the port, a handler or anything in Application.",
    Index = "`[Meter(name, unit)]` on the adapter",
    Doc = "docs/providers.md#Usage an adapter meters")]
public sealed class MeterAttribute : Attribute
{
    /// <param name="name">What it's known by downstream (<c>assistant.tokens.input</c>): lowercase words separated by dots, fixed, since reports are keyed by it.</param>
    /// <param name="unit">What its quantities count (<c>{token}</c>, <c>s</c>, <c>USD</c>), as OpenTelemetry writes a unit.</param>
    public MeterAttribute(string name, string unit)
    {
        Name = name;
        Unit = unit;
    }

    public string Name { get; }

    public string Unit { get; }

    /// <summary>
    /// Each report is a row committed in a transaction of its own beside the operation's (<see cref="IUsageRecords"/>), so neither
    /// its rollback nor a crash after it takes back what the vendor already counted. Unset, a report is observed alone: a
    /// <c>usage</c> product event and the <c>levee.usage</c> metric, nothing written.
    /// </summary>
    public bool Recorded { get; set; }
}

/// <summary>
/// Where an adapter reports usage a vendor counts outside <c>Levee.Http</c> (a CLI's tokens, a socket's seconds of audio, a
/// cost it computed): what happened, in a declared meter's unit. Whom it's for is Levee's: the operation, job, process step or
/// long step running, as a vendor's send is metered, so an adapter never names a tenant. A report outside any of them is refused.
/// </summary>
[Brief("Usage a vendor counts outside Levee.Http (a CLI's tokens, a socket's seconds of audio, a computed cost), per tenant",
    Shape = "[Meter(\"<your-area>.<your-meter>\", \"<YourUnit>\")] on the adapter (Recorded = true for a durable row; a unit as OpenTelemetry writes it, {token}, s, or an ISO 4217 code, USD), which takes IUsage and calls await usage.RecordAsync(\"<your-area>.<your-meter>\", quantity, ct) after the vendor's work, a decimal (a vendor's double read as decimal and rounded once, decimal.Round(cost, 6, MidpointRounding.AwayFromZero)); its result may be discarded (Levee logs and counts what isn't recorded), read where the app mustn't go on unrecorded, never reported again. Read back with IUsageRecords in a handler. Never a tenant, subject or table of the app's for it.",
    Index = "`[Meter]` on the adapter, `IUsage.RecordAsync` in it, `IUsageRecords` in a handler",
    Doc = "docs/providers.md#Usage an adapter meters")]
public interface IUsage
{
    /// <summary>
    /// Reports <paramref name="quantity"/> of <paramref name="meter"/>, attributed to the call running here. A recorded meter's
    /// report commits before this answers: <c>store.unavailable</c> when its record couldn't be confirmed (it may have committed),
    /// or a step's caller's refusal where it's no longer let into its scope, and nothing is observed for it. Either may be
    /// discarded: Levee logs it, counts it (<c>levee.usage.unrecorded</c>) and, while the store fails, says so in readiness.
    /// Read it where the caller mustn't go on unrecorded, and never report it again: that's another report. A meter no class
    /// declares, a negative quantity, or a report outside any operation's handler, process step or long step is a bug, thrown.
    /// </summary>
    Task<Result<Unit>> RecordAsync(string meter, decimal quantity, CancellationToken ct);
}

/// <summary>
/// The recorded meters' reports (<see cref="MeterAttribute.Recorded"/>), read in the operation's own transaction and scope (its
/// handler, or an admission of it): a tenant reads its own, a platform operation every tenant's; a held call its holder's and
/// those no holder's call made. A read of them keeps nothing, however <see cref="CachedAttribute"/>.
/// </summary>
[Brief("Usage a vendor counts outside Levee.Http (a CLI's tokens, a socket's seconds of audio, a computed cost), per tenant",
    Shape = "IUsageRecords.TotalsAsync(from, to, ct) in a handler reads the recorded reports of its scope and holder, summed (TotalsByHolderAsync per holder: what each agent cost; a call per window for a total per day), or ListAsync, each saying whose it is. No ledger, table or SQL of the app's for it.",
    Index = "`IUsageRecords.TotalsAsync(from, to, ct)` in a handler",
    Doc = "docs/providers.md#Usage an adapter meters")]
public interface IUsageRecords
{
    /// <summary>The reports recorded from <paramref name="from"/> up to <paramref name="to"/>, oldest first.</summary>
    Task<IReadOnlyList<UsageRecord>> ListAsync(DateTimeOffset from, DateTimeOffset to, CancellationToken ct);

    /// <summary>
    /// The reports from <paramref name="from"/> up to <paramref name="to"/> summed by scope, meter and unit: an invoice's lines.
    /// A total per day (or any window) is one call per window.
    /// </summary>
    Task<IReadOnlyList<UsageTotal>> TotalsAsync(DateTimeOffset from, DateTimeOffset to, CancellationToken ct);

    /// <summary>
    /// The reports from <paramref name="from"/> up to <paramref name="to"/> summed by scope, holder, meter and unit: what each
    /// agent (or whatever the app's holders are) cost, those no holder's call made on a line of their own.
    /// </summary>
    Task<IReadOnlyList<UsageTotal>> TotalsByHolderAsync(DateTimeOffset from, DateTimeOffset to, CancellationToken ct);
}

/// <summary>One recorded report.</summary>
/// <param name="Id">The report's id, which its <c>usage</c> product event carries.</param>
/// <param name="At">When it was recorded: the time of the transaction that wrote it.</param>
/// <param name="Scope">The scope it was recorded in: a tenant's key, <c>""</c> for an unscoped operation's, null for a platform operation's.</param>
/// <param name="Holder">
/// The holder its call held (<see cref="IHeldPrincipal"/>), as <see cref="ProductEvent.Holder"/> names it: null where the call
/// held none or reached every holder's rows.
/// </param>
/// <param name="Meter">The meter, as <see cref="MeterAttribute"/> names it.</param>
/// <param name="Unit">Its unit, as the meter declared it when it was recorded.</param>
/// <param name="Quantity">How much.</param>
/// <param name="Operation">The operation it was reported under: its handler's, or a process's (its input's type) for a step's.</param>
/// <param name="Entry">What dispatched that call, as <see cref="ProductEvent.Entry"/> names it: <c>http</c>, <c>job</c>, <c>process</c>, ...</param>
/// <param name="Subject">Who that operation or process ran for (<see cref="Principal.Subject"/>).</param>
/// <param name="SubjectKind">What kind of principal that was, as <see cref="ProductEvent.SubjectKind"/> names it: <c>user</c>, <c>system</c>, ...</param>
public sealed record UsageRecord(Guid Id, DateTimeOffset At, string? Scope, string? Holder, string Meter, string Unit, decimal Quantity, string Operation,
    string Entry, string Subject, string SubjectKind);

/// <summary>A meter's reports in one scope and unit (and holder, where summed by it), summed.</summary>
/// <param name="Scope">The scope, as <see cref="UsageRecord.Scope"/> names it.</param>
/// <param name="Holder">
/// The holder, as <see cref="UsageRecord.Holder"/> names it, from <see cref="IUsageRecords.TotalsByHolderAsync"/>: null on the
/// line of reports no holder's call made. Always null from <see cref="IUsageRecords.TotalsAsync"/>.
/// </param>
/// <param name="Meter">The meter.</param>
/// <param name="Unit">The unit its reports were recorded in.</param>
/// <param name="Quantity">Their sum, exact.</param>
/// <param name="Records">How many reports it sums.</param>
public sealed record UsageTotal(string? Scope, string? Holder, string Meter, string Unit, decimal Quantity, long Records);

/// <summary>Registered by the generated composition for each <see cref="MeterAttribute"/>; refused by hand (LEVEE020).</summary>
[System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
public static class LeveeMeters
{
    /// <param name="services">The composition root's services.</param>
    /// <param name="name">The meter's name.</param>
    /// <param name="unit">Its unit.</param>
    /// <param name="recorded">Whether each report is recorded durably.</param>
    /// <param name="declarer">The class declaring it, as a refusal names it.</param>
    public static void Declare(IServiceCollection services, string name, string unit, bool recorded, string declarer)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentException.ThrowIfNullOrWhiteSpace(declarer);
        if (!MeterNames.IsName(name) || !MeterNames.IsUnit(unit))
        {
            throw new ArgumentException(UsageChecks.Malformed.Format(declarer, name, unit));
        }
        services.AddSingleton(new MeterDeclaration(name, unit, recorded, declarer));
    }
}

/// <summary>One <see cref="MeterAttribute"/>, as its class's generated registration declared it.</summary>
internal sealed record MeterDeclaration(string Name, string Unit, bool Recorded, string Declarer);

/// <summary>Every meter the composition declares, by name: what a report's name is held to at run time.</summary>
internal sealed class Meters
{
    private readonly Dictionary<string, MeterDeclaration> _byName = new(StringComparer.Ordinal);

    public Meters(IEnumerable<MeterDeclaration> declared)
    {
        var problems = new List<string>();
        foreach (var each in declared)
        {
            if (!_byName.TryGetValue(each.Name, out var first))
            {
                _byName[each.Name] = each;
            }
            else if (first.Unit != each.Unit || first.Recorded != each.Recorded)
            {
                problems.Add(UsageChecks.DeclaredApart.Format(each.Name, first.Declarer, Said(first), each.Declarer, Said(each)));
            }
        }
        Problems = problems;
    }

    /// <summary>Each name two classes declare unalike, as the Host's start refuses it.</summary>
    public IReadOnlyList<string> Problems { get; }

    public IReadOnlyCollection<MeterDeclaration> All => _byName.Values;

    public MeterDeclaration? Of(string name) => _byName.GetValueOrDefault(name);

    private static string Said(MeterDeclaration meter) => $"\"{meter.Unit}\"{(meter.Recorded ? ", Recorded" : "")}";
}

/// <summary>
/// Whom a report is for, as Levee found it running: an operation's handler (a job's, a stream's), a long step, or an ordinary
/// step's own callback; and what its record is held to where it's recorded.
/// </summary>
internal sealed class UsageFor
{
    private UsageFor(ProviderCaller caller) => Caller = caller;

    public ProviderCaller Caller { get; }

    /// <summary>The operation whose handler reports it; null for a step's.</summary>
    public ICallContext? Call { get; private init; }

    /// <summary>The long step whose adapter reports it; null for anything else.</summary>
    public LongStep? Long { get; private init; }

    /// <summary>The ordinary step whose callback reports it; null for anything else.</summary>
    public StepMetering? Step { get; private init; }

    public Principal Principal => Call?.Principal ?? Long?.Caller ?? Step!.Caller;

    public WorkScope Scope => Call?.Scope ?? Caller.Scope;

    /// <summary>What dispatched it, as its record and its <c>usage</c> event spell it.</summary>
    public string Entry => EventFacts.Name(Caller.Entry);

    /// <summary>Its principal's kind, as its record and its <c>usage</c> event spell it.</summary>
    public string SubjectKind => EventFacts.Name(Dispatcher.KindOf(Principal));

    /// <summary>The run a step's record is held to; null for an operation's.</summary>
    public ProcessRun? Run => Long?.Run ?? Step?.Run;

    /// <summary>
    /// The call running here: a handler first (one a step dispatched is its own), then a long step, then an ordinary step's
    /// callback; null in a check, a task any of them left running, or work detached from one.
    /// </summary>
    public static UsageFor? Current() =>
        AmbientOperation.Current is { } call && AmbientOperation.Metered is { } metered ? new UsageFor(metered) { Call = call }
        : LongStep.Current is { } step ? new UsageFor(step.Metered) { Long = step }
        : !AmbientOperation.InCall && StepMetering.Current is { } running ? new UsageFor(running.Metered) { Step = running }
        : null;

    /// <summary>What reports it, as a refusal names it.</summary>
    public override string ToString() =>
        Long is { } step ? $"{step.Process}'s long step {step.Step}" : Step is { } ordinary ? $"{ordinary.Process}'s step {ordinary.Name}" : $"{Caller.Operation}'s handler";
}

/// <summary>
/// An ordinary step's callback running (<see cref="ProcessContext.StepAsync{T}"/>), never a long step's: what a port it calls
/// reports usage as, until the callback returns. Ended rather than unset, as a long step is: a task the callback left running
/// captured it, and reports for no one.
/// </summary>
internal sealed class StepMetering(Principal caller, WorkScope? scope, string process, string name, ProcessRun run)
{
    private static readonly AsyncLocal<StepMetering?> Ambient = new();

    private volatile bool _ended;

    public static StepMetering? Current => Ambient.Value is { _ended: false } current ? current : null;

    public Principal Caller { get; } = caller;

    /// <summary>Where its process is held: a tenant's, no one's, or null for the platform's.</summary>
    public WorkScope? Scope { get; } = scope;

    public string Process { get; } = process;

    public string Name { get; } = name;

    public ProcessRun Run { get; } = run;

    public ProviderCaller Metered { get; } = new(caller, scope ?? new WorkScope(null, ReadOnly: false), process, Entry.Process, Dispatcher.CredentialOf(caller));

    /// <summary>Current until the result is disposed, which ends it.</summary>
    public static IDisposable Enter(StepMetering step)
    {
        var outer = Ambient.Value;
        Ambient.Value = step;
        return new Ending(step, outer);
    }

    /// <summary>None current until the result is disposed: what's detached reports for no step.</summary>
    public static IDisposable Without()
    {
        var outer = Ambient.Value;
        Ambient.Value = null;
        return new Restoring(outer);
    }

    private sealed class Ending(StepMetering step, StepMetering? outer) : IDisposable
    {
        public void Dispose()
        {
            step._ended = true;
            Ambient.Value = outer;
        }
    }

    private sealed class Restoring(StepMetering? outer) : IDisposable
    {
        public void Dispose() => Ambient.Value = outer;
    }
}

/// <summary>A recorded report as it's written.</summary>
internal sealed record UsageEntry(Guid Id, string Meter, string Unit, decimal Quantity);

/// <summary>
/// Where a recorded meter's report is written: in a transaction of its own beside the operation's, or, for a step's, in a short
/// unit of its own held to the step's run. Levee.EntityFrameworkCore's, registered by <c>AddLeveePostgres</c>.
/// </summary>
internal interface IUsageLedger
{
    /// <summary>Committed and confirmed; or <c>store.unavailable</c> where that couldn't be confirmed. Anything else throws.</summary>
    Task<Result<Unit>> RecordAsync(UsageEntry entry, UsageFor recordedFor, CancellationToken ct);
}

/// <summary>Levee's <see cref="IUsage"/>: the meter checked, the report recorded where its meter says so, then observed.</summary>
internal sealed class Usage(Meters meters, IServiceProvider services, TimeProvider time, UsageRecording recording, ILoggerFactory? logs = null) : IUsage
{
    private readonly ILogger _log = logs?.CreateLogger("Levee") ?? Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance;

    public async Task<Result<Unit>> RecordAsync(string meter, decimal quantity, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(meter);
        if (AmbientOperation.Filtering is { } filtering)
        {
            throw filtering.Refuse(UsageChecks.FromFilter.Format(meter, filtering.Source));
        }
        var declared = meters.Of(meter)
            ?? throw new InvalidOperationException(UsageChecks.Undeclared.Format(meter,
                meters.All.Count == 0 ? "none is declared" : $"those declared are {string.Join(", ", meters.All.Select(m => m.Name).Order(StringComparer.Ordinal))}"));
        if (quantity < 0)
        {
            throw new InvalidOperationException(UsageChecks.Negative.Format(meter, quantity));
        }
        var at = time.GetUtcNow();
        var recordedFor = UsageFor.Current() ?? throw new InvalidOperationException(UsageChecks.OutsideCall.Format(meter, Where()));
        Guid? record = null;
        if (declared.Recorded)
        {
            if (recordedFor.Scope.Parent is not null)
            {
                throw new InvalidOperationException(UsageChecks.AtParentLevel.Format(meter, recordedFor));
            }
            var ledger = services.GetService<IUsageLedger>() ?? throw new InvalidOperationException(UsageChecks.Unrecordable.Format(meter, declared.Declarer));
            var id = Guid.CreateVersion7();
            var written = await ledger.RecordAsync(new UsageEntry(id, meter, declared.Unit, quantity), recordedFor, ct).ConfigureAwait(false);
            if (!written.IsSuccess)
            {
                Telemetry.UsageUnrecorded(meter, declared.Unit, recordedFor.Caller.Operation, recordedFor.Entry, written.Error.Code, _log);
                recording.Failed(at, meter, written.Error.Code);
                return written.Error;
            }
            recording.Recorded(at);
            record = id;
        }
        Observe(recordedFor.Caller, declared, quantity, record, at);
        return Unit.Value;
    }

    /// <summary>The metric, and the product event where a drain takes observed ones: neither ever fails the report.</summary>
    private void Observe(ProviderCaller caller, MeterDeclaration meter, decimal quantity, Guid? record, DateTimeOffset at)
    {
        Telemetry.Usage(meter.Name, meter.Unit, caller.Operation, EventFacts.Name(caller.Entry), quantity, _log);
        if (ObservedEvents.In(services) is not { } events)
        {
            return;
        }
        try
        {
            events.Publish(ObservedFacts.Usage(caller, new ProductEventUsage(meter.Name, meter.Unit, quantity) { Record = record }, at,
                Activity.Current?.TraceId.ToHexString(), events.AppVersion));
        }
        catch (Exception e)
        {
            Telemetry.ObservedFailed(_log, e, caller.Operation);
        }
    }

    /// <summary>Why nothing runs here, as the refusal says it.</summary>
    private static string Where() =>
        AmbientOperation.Checking ? "in a check (an access policy, an admission), which acts for no call"
        : AmbientOperation.Expired ? "from a task a handler or a check left running after it ended"
        : "where no operation's handler, process step or long step runs (a hosted loop, a Tool's own work, a task a step left running)";
}

/// <summary>
/// Whether the store is recording the recorded meters' reports, as the last one found it: what the Host's readiness says
/// (Levee.EntityFrameworkCore's check). Only the store failing (<c>store.unavailable</c>) counts against it: a caller refused
/// its scope is that caller's, never the Host's.
/// </summary>
internal sealed class UsageRecording
{
    private readonly Lock _gate = new();
    private (DateTimeOffset At, string Meter)? _failed;
    private DateTimeOffset _recorded = DateTimeOffset.MinValue;

    /// <summary>The newest report the store couldn't record or confirm, where none begun after it has been recorded.</summary>
    public (DateTimeOffset At, string Meter)? Failing
    {
        get
        {
            lock (_gate)
            {
                return _failed;
            }
        }
    }

    /// <remarks>
    /// Reports are judged by when they began, not when they ended: one begun before a report the store recorded, or before the
    /// failure already held, says nothing newer of the store.
    /// </remarks>
    public void Failed(DateTimeOffset at, string meter, string code)
    {
        if (code != LeveeErrors.StoreUnavailable)
        {
            return;
        }
        lock (_gate)
        {
            if (at > _recorded && (_failed is not { } failed || at > failed.At))
            {
                _failed = (at, meter);
            }
        }
    }

    public void Recorded(DateTimeOffset at)
    {
        lock (_gate)
        {
            _recorded = at > _recorded ? at : _recorded;
            if (_failed is { } failed && failed.At <= at)
            {
                _failed = null;
            }
        }
    }
}

/// <summary>What the Host's start refuses of the declared meters: one name two classes declare unalike.</summary>
internal sealed class MetersAtStart : ILeveeStartCheck
{
    public Task<IReadOnlyList<string>> ProblemsAsync(IServiceProvider services, CancellationToken ct)
    {
        var meters = services.GetRequiredService<Meters>();
        var problems = meters.Problems.ToList();
        if (services.GetService<IUsageLedger>() is null && meters.All.Where(m => m.Recorded).ToList() is { Count: > 0 } recorded)
        {
            problems.Add(UsageChecks.NoLedger.Format(string.Join(", ", recorded.Select(m => $"{m.Name} ({m.Declarer})"))));
        }
        return Task.FromResult<IReadOnlyList<string>>(problems);
    }
}

/// <summary>What Levee refuses of a meter or a report, with its fix.</summary>
internal static class UsageChecks
{
    private const string Area = "Metered usage";

    public static readonly RunTimeCheck Undeclared = new(Area,
        "The meter '{0}' was reported, and no class declares it ({1}), so nothing bounds the names a report, a metric or the catalog carries. "
        + "Fix: declare it on the adapter that reports it, [Meter(\"{0}\", \"<YourUnit>\")], or report one it declares.");

    public static readonly RunTimeCheck FromFilter = new(Area,
        "The meter '{0}' was reported from {1}'s filter: a filter decides before its delivery is kept, and uses no vendor's work it would meter, so the delivery is kept. "
        + "Fix: decide from the record or a read of the app's own data, await arrival.ReadAsync(new <YourLookup>(<YourArguments>), ct); report usage from the adapter of an operation the source's DeliverAsync sends once it's kept.");

    public static readonly RunTimeCheck Negative = new(Area,
        "The meter '{0}' was reported {1}: a report counts what was used, never a credit, so nothing was reported. "
        + "Fix: report what the vendor counted, zero or more; a refund is the app's own record against the invoice.");

    public static readonly RunTimeCheck OutsideCall = new(Area,
        "The meter '{0}' was reported {1}, so nothing names whom it's for, and an adapter never names a tenant itself. "
        + "Fix: report it from the adapter an operation's handler, a process's step or a long step calls, awaited before that call returns.");

    public static readonly RunTimeCheck AtParentLevel = new(Area,
        "The recorded meter '{0}' was reported from {1}, which runs at a parent's level, and a record is kept under a partition's scope, which a parent's level has none of. "
        + "Fix: report it from a partition's operation (IScopedOperation), or declare the meter observed alone (Recorded = false).");

    public static readonly RunTimeCheck NoUnit = new(Area,
        "The recorded meter '{0}' was reported from {1}, which runs in no unit of work Levee records beside (a subscription's). "
        + "Fix: report it from an operation's handler: a subscription reads, and work it needs is an operation it sends.");

    public static readonly RunTimeCheck Unrecordable = new(Area,
        "The recorded meter '{0}' ({1}) was reported, and nothing records it: the app registers no store of Levee's. "
        + "Fix: services.AddLeveePostgres<YourDbContext>() where the app composes, or declare the meter observed alone (Recorded = false).");

    public static readonly RunTimeCheck Malformed = new(Area,
        "{0} declares a meter named '{1}' in '{2}': a name is lowercase words of letters, digits and underscores separated by dots, at most 128 characters, "
        + "and a unit printable ASCII without spaces, at most 32. Fix: [Meter(\"<your-area>.<your-meter>\", \"<YourUnit>\")].");

    public static readonly RunTimeCheck Elsewhere = new(Area,
        "A recorded meter's report would be written somewhere else than the operation's own transaction is ({0}): the record goes where the operation's data is, so nothing was recorded. "
        + "Fix: name the app's host, database, role and search path in its connection string, not a physical connection initializer or a list of hosts, so a connection made from it reaches what the operation's does.");

    public static readonly RunTimeCheck Unacknowledged = new(Area,
        "The meter '{0}''s report {1} wasn't acknowledged by the database, so it isn't recorded: something between Levee and its writer answered for it. "
        + "Fix: let nothing intercept Levee's usage writer (levee_usage_record), and run Levee's schema and grants as released.");

    public static readonly StartupCheck DeclaredApart = new(Area,
        "The meter '{0}' is declared by {1} as {2} and by {3} as {4}: one name is one meter downstream, so the Host doesn't start. "
        + "Fix: declare it alike everywhere, or name the second its own meter.");

    public static readonly StartupCheck NoLedger = new(Area,
        "{0} recorded, and the app registers no store of Levee's to record a report in, so the Host doesn't start. "
        + "Fix: services.AddLeveePostgres<YourDbContext>() where the app composes, or declare each observed alone (Recorded = false).");
}
