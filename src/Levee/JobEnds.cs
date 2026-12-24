using System.Text.Json;

namespace Levee;

/// <summary>
/// The operation a job of this one sends, once, when Levee ends the job without its success: its attempts spent on a
/// transient failure, a refusal that won't pass, or its deadline (<see cref="JobOptions.Deadline"/>). Declared on the job's
/// operation, which writes; <typeparamref name="TDiscard"/> is an internal write in the same scope kind (LEVEE123), made
/// here from what the job's input says and how it ended, and sent as the job's caller in the job's scope.
/// </summary>
/// <typeparam name="TDiscard">The write that records the end: a message marked failed, a hold released.</typeparam>
[Brief("A job's failure recorded (a message marked failed, a hold released)",
    Shape = "IDiscardedAs<TDiscard> on the job's operation (Effects.Write), Discarded(JobDiscarded discarded) making an internal Effects.Write operation of its scope kind from the input and discarded.End, .ErrorCode, .MayHaveReached. Never a catch in the handler or a sweep over stuck rows.",
    Index = "`IDiscardedAs<TDiscard>` on the job's operation",
    Doc = "docs/jobs.md#A job that ends unfinished")]
public interface IDiscardedAs<TDiscard>
    where TDiscard : IOperation<Unit>
{
    /// <summary>The write that records the end, from this input and <paramref name="discarded"/>: what it was, never a message.</summary>
    TDiscard Discarded(JobDiscarded discarded);
}

/// <summary>
/// How a job ended without its success, as Levee recorded it once: why, the last failure's code and kind (codes only, never
/// a message, which is whatever a handler wrote), how many attempts ran its operation, and whether a billed send of the job's
/// may have reached its vendor (one with no outcome, or one handed to the wire, its credential not refused).
/// </summary>
public sealed record JobDiscarded(JobEnd End, string ErrorCode, ErrorKind ErrorKind, int Attempts, bool MayHaveReached);

/// <summary>Why a job ended without its success.</summary>
public enum JobEnd
{
    /// <summary>Its last attempt failed transiently with none left, or a run found it past its attempts (its runs crashed).</summary>
    AttemptsSpent,

    /// <summary>It failed with a refusal another attempt can't change (a validation, a conflict, the caller's access).</summary>
    Refused,

    /// <summary>Its deadline passed, before a run or before a send to a vendor (<c>job.deadline_passed</c>).</summary>
    DeadlinePassed,

    /// <summary>Oxbow ended it with no Levee worker deciding (cancelled through its client, its crash margin spent): sent best-effort.</summary>
    Abandoned,
}

/// <summary>A job's row, by its table and id: what its end is recorded under, and what a billed send of its run names.</summary>
internal sealed record JobLink(string Table, long Id)
{
    /// <summary>The attempt a run's link is held to, where the run marks what it sent: null for a link read back from its end.</summary>
    public DateTimeOffset? Attempted { get; init; }

    /// <summary>
    /// The execution Oxbow ended, for an end decided with no attempt holding it: recorded only while that execution is still
    /// the job's, so a delayed decision never ends one staff ran again.
    /// </summary>
    public DateTimeOffset? Ended { get; init; }
}

/// <summary>
/// What a job's run adds to its operation's call: its deadline, the job its billed sends name, what runs first in its unit
/// (the attempt's lock, a discard's hold on its end) and last before it commits (its success, a discard delivered), whether
/// it's a discard (what it sends is held to its own unit), and the scope a discard must run in.
/// </summary>
/// <summary>
/// A test's hold on a job's run (Levee.Testing's <c>JobBarrier</c>): asked as a job's operation, or its discard, is about to run,
/// authorized in <c>scope</c> and before its unit of work opens. Registered by Levee.Testing alone.
/// </summary>
internal interface IJobGate
{
    Task BeforeAsync(OperationDescriptor operation, WorkScope scope, CancellationToken ct);
}

internal sealed record JobRun
{
    public DateTimeOffset? Deadline { get; init; }

    /// <summary>Under a dev capture, the job's attempt whose call this is: the first call it dispatches is recorded into it.</summary>
    public DevAttempt? Attempt { get; init; }

    /// <summary>Under a dev capture, the call that enqueued the job, for a call that isn't its attempt's own (a discard's).</summary>
    public string? LinkedCall { get; init; }

    public JobLink? Link { get; init; }

    public Func<IServiceProvider, CancellationToken, Task>? Open { get; init; }

    public Func<IServiceProvider, CancellationToken, Task>? Committing { get; init; }

    public bool Discarding { get; init; }

    /// <summary>
    /// Where it was authorized: as its row kept it, or its end did for a row from before targets were kept, null where neither
    /// did. Its holder none for one from before 0.17.0.
    /// </summary>
    public WorkScope? Target { get; init; }
}

/// <summary>
/// The end of a job whose operation declares a discard, as recorded: its state, the frozen facts, the discard's operation and
/// input (sealed where jobs seal), and whom and where it runs for.
/// </summary>
internal sealed record JobEndRow(JobLink Job, string State, JobDiscarded? Discarded, string? Discard, string? Input, bool Sealed, JobEndCaller Caller,
    WorkScope Target)
{
    public const string Succeeded = "succeeded";
    public const string Pending = "pending_discard";
    public const string Delivered = "discarded";
    public const string Refused = "discard_refused";
}

/// <summary>
/// Who a job runs as, as its envelope says: what a discard is restored as, its run's credential included, and the binding of
/// the delivery that enqueued it, if one did.
/// </summary>
internal sealed record JobEndCaller(string Subject, bool System, string? Scope, CredentialKind? Credential, SubjectKind? Kind = null, bool Member = false,
    string[]? Access = null, bool Guest = false, DeliveryBound? Bound = null, string? Holder = null);

/// <summary>
/// Levee's record of each job's end (<c>levee_job_end</c>), reached only through its functions, in the unit of work open in
/// the current DI scope: the operation's (the attempt's lock, its success, a discard's delivery), or one of Levee's own,
/// which runs no app code and is marked so first (<see cref="OwnAsync"/>).
/// </summary>
internal interface IJobEnds
{
    /// <summary>
    /// Marks this transaction Levee's own bookkeeping of ends, which every function but the attempt's lock and the discard's
    /// own requires: never in a unit that runs a handler, whose SQL would then reach every job's end.
    /// </summary>
    Task OwnAsync(CancellationToken ct);

    /// <summary>Whether the schema keeps job ends and the role may reach them: an installation from before 0.0.1-alpha.6.6 doesn't.</summary>
    Task<bool> InstalledAsync(CancellationToken ct);

    /// <summary>Takes the attempt's lock in this transaction, or throws <see cref="AttemptSuperseded"/>.</summary>
    Task HoldAsync(JobLink job, DateTimeOffset attempted, CancellationToken ct);

    /// <summary>Records the job succeeded, under the attempt's lock, as its operation commits.</summary>
    Task SucceededAsync(JobLink job, DateTimeOffset attempted, CancellationToken ct);

    Task<JobEndRow?> FindAsync(JobLink job, CancellationToken ct);

    /// <summary>
    /// Whether a billed send of the job's may have reached its vendor, read under the attempt's lock (none for an end Oxbow
    /// decided), which <see cref="DecideAsync"/> then records in the same transaction.
    /// </summary>
    Task<bool> ReachedAsync(JobLink job, DateTimeOffset? attempted, CancellationToken ct);

    /// <summary>
    /// Records the end once, under the attempt's lock (none for an end Oxbow decided, whose job is final): the row as it is
    /// after, a success committed first included.
    /// </summary>
    Task<JobEndRow> DecideAsync(JobLink job, DateTimeOffset? attempted, JobDiscarded discarded, string discard, string input, bool @sealed, JobEndCaller caller,
        CancellationToken ct);

    /// <summary>
    /// Marks this transaction the job's discard's unit, then locks the pending end in it: false when it's been delivered or
    /// refused since.
    /// </summary>
    Task<bool> TakeAsync(JobLink job, CancellationToken ct);

    /// <summary>The pending end delivered, as the discard's unit commits.</summary>
    Task DeliveredAsync(JobLink job, CancellationToken ct);

    /// <summary>
    /// The discard refused for good, in a transaction of Levee's own; recorded with <paramref name="discarded"/> where no end
    /// was yet. By a run, under its attempt's lock (<paramref name="attempted"/>), or throws <see cref="AttemptSuperseded"/>.
    /// </summary>
    Task RefusedAsync(JobLink job, DateTimeOffset? attempted, string code, JobDiscarded discarded, JobEndCaller caller, WorkScope target, CancellationToken ct);

    /// <summary>The pending ends of <paramref name="jobs"/> whose job is gone or final: what no run of the job will deliver.</summary>
    Task<IReadOnlyList<JobEndRow>> StrandedAsync(string jobs, CancellationToken ct);

    /// <summary>Removes the ends delivered, refused or succeeded whose job's row is gone. A pending one stays.</summary>
    Task SweepAsync(string jobs, CancellationToken ct);
}

/// <summary>The discard a pending end found delivered or refused since: nothing to send.</summary>
internal sealed class DiscardSettled() : Exception("The job's discard was delivered or refused already.");

/// <summary>Each operation's discard, read once from what it declares.</summary>
internal static class JobDiscards
{
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<Type, Type[]> Declared = new();

    /// <summary>Every <c>TDiscard</c> <paramref name="operation"/> declares: one, or none.</summary>
    public static IReadOnlyList<Type> Of(Type operation) => Declared.GetOrAdd(operation, t => [.. t.GetInterfaces()
        .Where(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IDiscardedAs<>))
        .Select(i => i.GenericTypeArguments[0])
        .OrderBy(d => d.FullName, StringComparer.Ordinal)]);

    /// <summary><paramref name="operation"/>'s discard for <paramref name="discarded"/>, as its own method makes it: a job's operation, or a process's input.</summary>
    public static IOperation Make(object operation, Type discard, JobDiscarded discarded)
    {
        var method = typeof(IDiscardedAs<>).MakeGenericType(discard).GetMethod(nameof(IDiscardedAs<IOperation<Unit>>.Discarded))!;
        try
        {
            return (IOperation)(method.Invoke(operation, [discarded])
                ?? throw new InvalidOperationException(JobEndChecks.DiscardNull.Format(operation.GetType().Name, discard.Name)));
        }
        catch (System.Reflection.TargetInvocationException e) when (e.InnerException is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(e.InnerException);
            throw;
        }
    }

    /// <summary>
    /// <paramref name="operation"/>'s discard, while it's still the one a job of it was enqueued with (<paramref name="recorded"/>):
    /// null once it declares another, or none, when the job's end is no longer Levee's.
    /// </summary>
    public static Type? StillDeclared(OperationCatalog catalog, OperationDescriptor operation, string recorded) =>
        Of(operation.InputType) is [var discard] && catalog.Find(discard)?.Name == recorded ? discard : null;

    /// <summary>
    /// LEVEE123 again, for an assembly the build didn't judge: a discard is declared on a write, and is an internal write of
    /// the same scope kind, in the catalog, that may run again and declares no discard of its own.
    /// </summary>
    public static IEnumerable<string> Refusals(IReadOnlyList<OperationDescriptor> operations)
    {
        var byType = operations.ToDictionary(o => o.InputType);
        foreach (var job in operations)
        {
            var discards = Of(job.InputType);
            if (discards.Count == 0)
            {
                continue;
            }
            if (discards.Count > 1)
            {
                yield return JobEndChecks.SeveralDiscards.Format(job.Name, string.Join(", ", discards.Select(d => d.Name)));
                continue;
            }
            if (!job.Effects.HasFlag(Effects.Write) || job.Streams)
            {
                yield return JobEndChecks.DiscardOnRead.Format(job.Name, discards[0].Name);
            }
            if (!byType.TryGetValue(discards[0], out var discard))
            {
                // A client's catalog (a Contracts project's, a web's) holds nothing internal, so a public job's discard is never in
                // it; the platform's composes every internal operation it references, judged there (LEVEE123).
                if (discards[0].GetCustomAttributes(typeof(OperationAttribute), inherit: false) is not [OperationAttribute { Internal: true }])
                {
                    yield return JobEndChecks.DiscardUncatalogued.Format(job.Name, discards[0].Name);
                }
                continue;
            }
            if (DiscardFit.Unfit(job.Name, ScopeKind(job), (discard.Internal, (int)discard.Effects, discard.Idempotency == Idempotency.None, ScopeKind(discard)),
                    Of(discard.InputType).Count > 0) is { } why)
            {
                yield return JobEndChecks.DiscardUnfit.Format(job.Name, discard.Name, why);
            }
        }
    }

    /// <summary>
    /// LEVEE123 again for each process's input that declares a discard: an internal write of the catalog's, in any scope kind
    /// (a process runs where it was started, which its run holds the discard to), that may run again and declares none of its own.
    /// </summary>
    public static IEnumerable<string> ProcessRefusals(OperationCatalog catalog, IEnumerable<Type> inputs)
    {
        foreach (var input in inputs)
        {
            var discards = Of(input);
            if (discards.Count == 0)
            {
                continue;
            }
            if (discards.Count > 1)
            {
                yield return JobEndChecks.SeveralDiscards.Format(input.Name, string.Join(", ", discards.Select(d => d.Name)));
                continue;
            }
            if (catalog.Find(discards[0]) is not { } discard)
            {
                yield return JobEndChecks.DiscardUncatalogued.Format(input.Name, discards[0].Name);
                continue;
            }
            var kind = ScopeKind(discard);
            if (DiscardFit.Unfit(input.Name, kind, (discard.Internal, (int)discard.Effects, discard.Idempotency == Idempotency.None, kind), Of(discard.InputType).Count > 0) is { } why)
            {
                yield return JobEndChecks.DiscardUnfit.Format(input.Name, discard.Name, why);
            }
        }
    }

    private static string ScopeKind(OperationDescriptor descriptor) => DiscardFit.ScopeKind(descriptor.Platform, descriptor.CallerScoped, descriptor.Unscoped);

    /// <summary>The discard's input, as the wire writes it: what's recorded once and sent on every delivery.</summary>
    public static JsonElement Written(OperationDescriptor discard, IOperation made) => ContractWire.Snapshot(discard, made) is { IsSuccess: true } snapshot
        ? snapshot.Value.Wire
        : throw new InvalidOperationException(JobEndChecks.DiscardUnwritable.Format(discard.Name));
}

/// <summary>What a job's end refuses, at start or as it runs: each a bug, with its fix.</summary>
internal static class JobEndChecks
{
    private const string Area = "Jobs";

    private const string Shape = "IDiscardedAs<TDiscard> on a write's operation, TDiscard an internal Effects.Write operation of its scope kind";

    public static readonly StartupCheck SeveralDiscards = new(Area,
        "{0} declares several discards ({1}), and a job's end is recorded by one. Fix: keep one IDiscardedAs<TDiscard>; what else its end "
        + "does is that operation's handler's.");

    public static readonly StartupCheck DiscardOnRead = new(Area,
        "{0} declares its discard {1}, but it doesn't write, and a discard records the end of a write's job, in the unit its success commits "
        + "in. Fix: declare the discard on the write the job runs (Effects.Write), " + Shape + ".");

    public static readonly StartupCheck DiscardUncatalogued = new(Area,
        "{0}'s discard {1} isn't an operation in the catalog, so nothing would run it. Fix: declare it [Operation(..., Internal = true, "
        + "Effects = Effects.Write, Idempotency = Idempotency.Idempotent)] with a handler.");

    public static readonly StartupCheck DiscardUnfit = new(Area,
        "{0}'s discard {1} {2}. Fix: declare it [Operation(..., Internal = true, Effects = Effects.Write, Idempotency = Idempotency.Idempotent)] in "
        + "{0}'s scope kind, as LEVEE123 says.");

    public static readonly RunTimeCheck DiscardNull = new(Area,
        "{0}.Discarded answered null, and a job's end is sent as the {1} it makes. Fix: make one from the input and the end's codes.");

    public static readonly RunTimeCheck DiscardUnwritable = new(Area,
        "{0}, a job's discard, isn't one the contract wire writes, so it can't be recorded to send. Fix: give it the contract language's "
        + "members only (LEVEE104).");

    public static readonly RunTimeCheck DiscardSendsWrite = new(Area,
        "{0} is a job's discard, and sent {1}, a write: what a discard does is its own unit's, so its record covers all of it. Fix: write it "
        + "in {0}'s handler, through its ports.");

    public static readonly RunTimeCheck DiscardSecretUnsealed = new(Area,
        "{0}'s discard {1} carries {2}, a secret, and a job's end keeps its discard's input until it's sent, but jobs don't seal. Fix: "
        + "pass a reference to it, or seal them: AddLeveeJobs(sealSecrets: true) with Oxbow's AddArgsEncryption.");
}

/// <summary>
/// A Host that runs Levee's jobs: the operations of its catalog that declare a discard, whose ends the store must record
/// before the Host starts.
/// </summary>
internal sealed class JobEndsUsed(OperationCatalog catalog, IEnumerable<Type>? processInputs = null)
{
    private readonly IReadOnlyList<Type> _inputs = [.. (processInputs ?? []).Where(i => JobDiscards.Of(i).Count > 0)];

    public IReadOnlyList<string> Discarding { get; } = [.. catalog.All.Where(o => JobDiscards.Of(o.InputType).Count > 0).Select(o => o.Name)];

    /// <summary>The processes whose inputs declare a discard, by their input's name.</summary>
    public IReadOnlyList<string> Processes => [.. _inputs.Select(i => i.Name)];

    /// <summary>The discards those operations and processes declare, by name: what a pending end may still be delivered as.</summary>
    public IReadOnlySet<string> Discards => catalog.All.Select(o => o.InputType).Concat(_inputs).SelectMany(JobDiscards.Of).Select(d => catalog.Find(d)?.Name)
        .OfType<string>().ToHashSet(StringComparer.Ordinal);

    /// <summary>The operations in <paramref name="discarding"/>, and the processes' inputs in <paramref name="processes"/>, as a start check names them, before what they declare.</summary>
    public static string Named(IReadOnlyList<string> discarding, IReadOnlyList<string>? processes = null)
    {
        processes ??= [];
        var named = new List<string>();
        if (discarding.Count > 0)
        {
            named.Add(discarding.Count == 1 ? $"{discarding[0]}, a job's operation," : $"{string.Join(", ", discarding)}, jobs' operations,");
        }
        if (processes.Count > 0)
        {
            named.Add(processes.Count == 1 ? $"{processes[0]}, a process's input," : $"{string.Join(", ", processes)}, processes' inputs,");
        }
        return $"{string.Join(" and ", named)} {(discarding.Count + processes.Count == 1 ? "declares" : "declare")}";
    }
}
