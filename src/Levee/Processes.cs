using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text.Json;

namespace Levee;

/// <summary>
/// A process: long-running work an operation starts (an agent's turn that runs for minutes, a backfill between pauses), run
/// as a job, outside any transaction. It reaches the app only by sending operations, as the caller that started it and in
/// the scope it was started in, so each one commits on its own and nothing is held open while it waits. A run that's
/// retried or snoozed starts again from the top, and resumes where it was through its steps
/// (<see cref="ProcessContext.StepAsync{T}"/>): each one done is answered from its record, not done again.
/// Implemented in Application, its I/O through ports; started with <see cref="IJobs.StartAsync{TInput}"/>.
/// </summary>
/// <typeparam name="TInput">What it's started with, stored with the job: renaming it strands runs still queued.</typeparam>
[Brief("Work that runs for minutes, or resumes where it stopped (an agent's turn, a backfill)",
    Shape = "A process: an IProcess<TInput> in Application, started by IJobs.StartAsync, each step a ProcessContext.StepAsync recorded on success, so a rerun resumes. Each step sends an operation, committed alone under a key Levee makes of the process, step and write, so a rerun gets back what it committed rather than rerunning its handler, in any order (the same write twice in one run is refused); a vendor's send is an Effects.External operation the step sends, keyed from the process's input, since its handler reruns if the run ends before it commits.",
    Index = "an `IProcess<TInput>`, started with `IJobs.StartAsync`",
    Doc = "docs/jobs.md#Long-running work")]
[Brief("A nightly run over thousands of rows",
    Shape = "An Oxbow periodic job (AddPeriodicJob, in Composition) whose worker sends an internal, platform operation as a SystemPrincipal; that operation starts an IProcess<TInput> per tenant, so each retries and resumes on its own. Never a hosted loop, which runs on every node.",
    Index = "Oxbow's `AddPeriodicJob`, sending an operation that starts an `IProcess<TInput>` per tenant",
    Doc = "docs/jobs.md#Scheduled work")]
public interface IProcess<in TInput>
    where TInput : notnull
{
    Task RunAsync(TInput input, ProcessContext context, CancellationToken ct);
}

/// <summary>Who a process runs as and where, and its one way into the app.</summary>
public sealed class ProcessContext
{
    private readonly Dispatcher _dispatcher;
    private readonly Func<string, Func<CancellationToken, Task<string>>, CancellationToken, Task<string>> _step;
    private readonly bool _sealed;
    private readonly ProcessRun? _run;
    private readonly Func<CancellationToken, Task>? _heartbeat;

    // dispatcher: what it sends through, as its principal, which holds it to its scope and its attempt; step: runs a step whose
    // result is recorded under its name, or answers the one recorded (the job's own); sealedResults: whether what it records
    // is sealed at rest, as a sealed process's input is; run: what keys the writes its steps send, null where nothing does.
    internal ProcessContext(Principal principal, string? scope, int attempt, Dispatcher dispatcher,
        Func<string, Func<CancellationToken, Task<string>>, CancellationToken, Task<string>> step, bool sealedResults, ProcessRun? run = null,
        Func<CancellationToken, Task>? heartbeat = null)
    {
        Principal = principal;
        Scope = scope;
        Attempt = attempt;
        _dispatcher = dispatcher;
        _step = step;
        _sealed = sealedResults;
        _run = run;
        _heartbeat = heartbeat;
    }

    /// <summary>The caller that started it, restored.</summary>
    public Principal Principal { get; }

    /// <summary>The scope it was started in; null for the platform's.</summary>
    public string? Scope { get; }

    /// <summary>Which attempt this is, from 1: a failed run is retried with the next. A snooze isn't an attempt, so a process that snoozes knows where it is from its own state, not from this.</summary>
    public int Attempt { get; }

    /// <summary>
    /// Sends <paramref name="operation"/> through the pipeline as the process's caller, in its scope, committed on its own. A
    /// write sent in a step runs once: it's keyed by the process, the step and what it is (its input, where it runs, the
    /// caller's key when one is passed), so a rerun of the step is answered what it committed; the same write sent twice in
    /// one run of a step is a bug, refused before its handler runs. One sent outside a step gets no step key: it runs again on every run. A
    /// process runs at least once, so it sends only what may run again: an operation declaring <see cref="Idempotency.None"/>
    /// is a bug, answered <c>internal</c> before its handler runs.
    /// </summary>
    public Task<Result<TResult>> SendAsync<TResult>(IOperation<TResult> operation, CancellationToken ct) => _dispatcher.SendAsync(operation, Principal, ct);

    /// <summary>
    /// One step of the process, recorded under <paramref name="name"/> once it succeeds: a later run (after a failed attempt,
    /// a snooze, a rescue) gets the recorded result back instead of running it again, so a process written from the top
    /// resumes where it was. A failure records nothing, so the next run tries it again. A run that dies after the step acted
    /// but before its result was recorded runs it again: each operation it sent is answered what it committed, its handler
    /// not run twice, but a port's call made in the step itself is made again, and a vendor's keyed action is sent only from an
    /// <see cref="Effects.External"/> operation's handler, so a vendor's send is an operation the step sends.
    /// </summary>
    /// <param name="name">What the step does, unique in the process: its result's identity, and its sends' keys', so renaming it runs it again.</param>
    /// <param name="run">The step: an operation sent (<see cref="SendAsync{TResult}"/>), or a port's call that only reads.</param>
    /// <param name="ct">Passed to <paramref name="run"/>.</param>
    public async Task<Result<T>> StepAsync<T>(string name, Func<CancellationToken, Task<Result<T>>> run, CancellationToken ct)
        where T : notnull
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(run);
        // Before it acts: a step whose result can't be recorded, or read back once it is, would act again on every run.
        if (OperationCatalog.Unreadable(typeof(T)) is { } unreadable)
        {
            throw new InvalidOperationException($"Step {name}'s result {typeof(T).Name} isn't one a step can record and read back: {unreadable}");
        }
        if (!_sealed && LeveeJson.FindSecret(typeof(T), LeveeJson.Options) is { } declared)
        {
            throw new InvalidOperationException(ProcessChecks.StepSecret.Format(name, declared));
        }
        try
        {
            var recorded = await _step(name, async token =>
            {
                // Set in this lambda's own context: whatever it runs, and only that, sends as this step.
                ProcessStep.Current = _run is null ? null : new ProcessStep(_run, name);
                var result = await run(token).ConfigureAwait(false);
                if (!result.IsSuccess)
                {
                    throw new StepFailed(result.Error);
                }
                // Written once, then read back from what was written: one its type can't read again (a choice's subtype it
                // doesn't name), or null, is refused here rather than recorded for good, and answered on every run.
                var wire = JsonSerializer.SerializeToUtf8Bytes(result.Value, LeveeJson.Options);
                _ = Read<T>(name, wire);
                // Held below what its type says, as the catalog publishes it: T's own arguments are lost at run time, the rest isn't.
                using (var written = JsonDocument.Parse(wire))
                {
                    if (ContractNulls.Find(written.RootElement, typeof(T), ContractNulls.Of(typeof(T), takesNull: false)) is { } at)
                    {
                        throw new InvalidOperationException(ProcessChecks.StepHeldNull.Format(name, at));
                    }
                }
                // Kept as the wire's bytes, not as JSON: Oxbow keeps a step's result as jsonb, which refuses some of what the wire
                // writes (a \u0000 in a string).
                return Convert.ToBase64String(wire);
            }, ct).ConfigureAwait(false);
            return Result<T>.Success(Read<T>(name, Convert.FromBase64String(recorded)));
        }
        catch (StepFailed failed)
        {
            return failed.Error;
        }
    }

    /// <summary>
    /// A step's result read back as a caller reads an answer (<see cref="LeveeJson.Answers"/>): one recorded before a deploy
    /// that removed a member still reads, as a key's kept answer does, so what the published catalog calls safe for an answer
    /// is safe for every reader of one.
    /// </summary>
    private static T Read<T>(string step, byte[] wire)
        where T : notnull =>
        JsonSerializer.Deserialize<T>(wire, LeveeJson.Answers)
            ?? throw new InvalidOperationException(ProcessChecks.StepNull.Format(step));

    /// <summary>
    /// Walks every root a page at a time, each page one step (<c>{name}:1</c>, <c>{name}:2</c>, ...) sending the operation
    /// <paramref name="page"/> makes for the cursor: an operation of the app's that reads the roots past it (keyset, in a
    /// stable order), enqueues one job per root (<c>Unique</c>, on a queue of its own, whose workers set the rate) in its own
    /// transaction, and answers how many it queued, the cursor past its last root, and whether it was the last page. A page's
    /// write runs once, so a run that ends between pages resumes at the next, enqueuing none twice. A page that fails is
    /// answered as its failure, for the process to snooze or fail on; a page that isn't done and doesn't move its cursor is a
    /// bug, thrown before it's sent again. A page's write is kept under its input, so <paramref name="page"/> must make the same
    /// input on every run: a value of the clock's or the deploy's (a version constant) is the process's input, never the factory's.
    /// </summary>
    /// <param name="name">What the walk is, unique in the process: each page's step is named by it and its number, so renaming it walks again from <paramref name="start"/>.</param>
    /// <param name="start">The cursor before the first root.</param>
    /// <param name="page">The page's operation for a cursor: a write, sent as the process's caller, in its scope.</param>
    /// <param name="ct">Passed to each page's step.</param>
    /// <returns>How many jobs every page queued, the pages a rerun resumed past included.</returns>
    public async Task<Result<int>> EachPageAsync<TCursor, TPage>(string name, TCursor start, Func<TCursor, IOperation<TPage>> page, CancellationToken ct)
        where TCursor : notnull
        where TPage : notnull, IPageQueued<TCursor>
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(page);
        var cursor = start;
        var queued = 0;
        for (var n = 1; ; n++)
        {
            var at = cursor;
            var answered = await StepAsync($"{name}:{n.ToString(CultureInfo.InvariantCulture)}", t => SendAsync(page(at), t), ct).ConfigureAwait(false);
            if (!answered.IsSuccess)
            {
                return answered.Error;
            }
            queued += answered.Value.Queued;
            if (answered.Value.Done)
            {
                return queued;
            }
            // The next page would be this one again, recorded under another step: the walk would never end. Compared as the
            // contract writes them, so a cursor equal only by value (a byte[]) is caught too.
            if (JsonSerializer.SerializeToUtf8Bytes(answered.Value.Next, LeveeJson.Options).AsSpan()
                .SequenceEqual(JsonSerializer.SerializeToUtf8Bytes(at, LeveeJson.Options)))
            {
                throw new InvalidOperationException(ProcessChecks.PageStuck.Format(name, n));
            }
            cursor = answered.Value.Next;
        }
    }

    /// <summary>
    /// Tells the queue this run is alive, for a step that computes for minutes without sending: once a run has heartbeat, it's
    /// rescued only after Oxbow's <c>RescueStuckJobsAfter</c> passes without one. A step heartbeats as it starts, and never
    /// again on its own. It doesn't extend the run's timeout (<see cref="JobOptions.Timeout"/>). Throttled: call it as often as
    /// is convenient.
    /// </summary>
    public Task HeartbeatAsync(CancellationToken ct) => _heartbeat?.Invoke(ct) ?? Task.CompletedTask;

    /// <summary>Ends this run and runs the process again after <paramref name="delay"/>, from the top.</summary>
    [DoesNotReturn]
    public void Snooze(TimeSpan delay) => throw new ProcessSnoozed(delay, Principal.Subject);
}

/// <summary>
/// What a page of a walk answers (<see cref="ProcessContext.EachPageAsync{TCursor, TPage}"/>): how many jobs it queued, the
/// cursor past its last root, and whether it was the last page. The page operation's result, a record of the app's, implements
/// it with its own members (<c>record EstimatesQueued(int Queued, Guid Next, bool Done) : IPageQueued&lt;Guid&gt;</c>).
/// </summary>
[Brief("Recompute or migrate every row, without flooding the queue",
    Shape = "A process walking the rows a page at a time: context.EachPageAsync(\"<your-walk>\", <start>, after => new <YourPage>(after), ct), each page an app operation reading the roots past the cursor (keyset, its own order) and enqueues one job per root (new JobOptions(Queue: \"<your-queue>\", Unique: true)) in one transaction, answering an IPageQueued<TCursor> record (Queued, Next, Done). The queue's MaxWorkers sets each node's rate, Oxbow's QueueOptions.RateLimit the whole. Never one operation reading every row, nor jobs enqueued from a loop outside a step.",
    Index = "`context.EachPageAsync(...)` in a process, each page an operation answering an `IPageQueued<TCursor>`",
    Doc = "docs/jobs.md#A backfill, a page at a time")]
public interface IPageQueued<out TCursor>
{
    /// <summary>How many jobs the page enqueued: a duplicate <c>Unique</c> skipped isn't one.</summary>
    int Queued { get; }

    /// <summary>The cursor past the page's last root, which the next page reads from.</summary>
    TCursor Next { get; }

    /// <summary>Whether this was the last page: one that read fewer roots than it asked for.</summary>
    bool Done { get; }
}

/// <summary>
/// One run of a process, by the principal it sends as: what holds each write to the attempt, and what names the process in the
/// keys its steps' writes are sent with.
/// </summary>
internal sealed class ProcessRun
{
    // A unit separator: no caller's key holds a control character, so none can name, or release, a process's.
    internal const char Separator = '\u001F';

    /// <param name="jobs">The table its job is in: job ids are each table's own, so the table is the process's identity too.</param>
    /// <param name="job">Its job: the same on every run, so a rerun derives the keys its first run did, and no other process's.</param>
    /// <param name="enlist">Runs first in each write's transaction (the attempt's lock), and throws <see cref="AttemptSuperseded"/> once it's no longer the one running.</param>
    /// <param name="seal">How a kept result is sealed at rest, as the process's step results are; null where they aren't.</param>
    /// <param name="ends">Whether its end is recorded (its input declares a discard): its sends' billed records then name its job, which its end reads.</param>
    /// <param name="attempted">The attempt running it, which what its sends mark of its job is held to.</param>
    public ProcessRun(string jobs, long job, Func<IServiceProvider, CancellationToken, Task> enlist, ResultSeal? seal, bool ends = false,
        DateTimeOffset? attempted = null)
        : this($"process{Separator}{jobs}{Separator}{job.ToString(System.Globalization.CultureInfo.InvariantCulture)}{Separator}", enlist, seal)
    {
        Link = ends ? new JobLink(jobs, job) { Attempted = attempted } : null;
    }

    /// <summary>Its job, as a billed send names it, where its end is recorded; null where it isn't.</summary>
    public JobLink? Link { get; }

    private ProcessRun(string keyPrefix, Func<IServiceProvider, CancellationToken, Task> enlist, ResultSeal? seal)
    {
        KeyPrefix = keyPrefix;
        Enlist = enlist;
        Seal = seal;
    }

    /// <summary>
    /// A vendor's delivery's processing: its writes keyed by the delivery, not by the job that runs it, so a delivery given a
    /// job again (stranded, or replayed) is answered what its earlier jobs committed. The inbox's sweep releases them.
    /// </summary>
    public static ProcessRun OfDelivery(Guid receipt, Func<IServiceProvider, CancellationToken, Task> enlist, ResultSeal seal) =>
        new($"inbound{Separator}{receipt}{Separator}", enlist, seal);

    public Func<IServiceProvider, CancellationToken, Task> Enlist { get; }

    public ResultSeal? Seal { get; }

    /// <summary>What begins every key this process's writes are kept under, and nothing else's: what the sweep releases by.</summary>
    public string KeyPrefix { get; }
}

/// <summary>
/// Seals a kept result and opens it again: the protector the process's step results are sealed with. <see cref="Key"/> is its
/// keyed hash, the same on every node, which a step's write carrying a secret is keyed by.
/// </summary>
internal sealed record ResultSeal(Func<string, string> Seal, Func<string, string> Open, Func<byte[], byte[]> Key);

/// <summary>
/// The step a process's run is in, flowing with what it runs: each write the run's principal sends in it, by its context or a
/// helper handed the principal, is keyed by what it is, and sent once in the run.
/// </summary>
internal sealed class ProcessStep(ProcessRun run, string name)
{
    private static readonly AsyncLocal<ProcessStep?> Ambient = new();

    private readonly HashSet<(string Scope, string Operation, string Key)> _sent = [];

    public static ProcessStep? Current
    {
        get => Ambient.Value;
        set => Ambient.Value = value;
    }

    public ProcessRun Run { get; } = run;

    public string Name { get; } = name;

    /// <summary>
    /// The key a write is kept under: the process, then a hash of the step, the caller's own key when it sent one, and the
    /// input with where it runs (<paramref name="input"/>, its scope's kind; the scope itself, the operation and the subject
    /// are the key's row's own). What it is names it, not when it's sent, so a rerun matches each write to its first
    /// whatever order it sends them in, or whichever it skips; another input, or another scope, is another write.
    /// </summary>
    public StepKey KeyOf(string operation, WorkScope scope, string? callerKey, byte[] input)
    {
        using var hash = System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256);
        foreach (var part in (byte[][])[System.Text.Encoding.UTF8.GetBytes(Name), System.Text.Encoding.UTF8.GetBytes(callerKey ?? ""), input])
        {
            // Each part's length first, so no two splits of the same bytes hash alike.
            hash.AppendData(BitConverter.GetBytes(part.Length));
            hash.AppendData(part);
        }
        return new StepKey(this, operation, scope.Key ?? "", $"{Run.KeyPrefix}{Convert.ToHexStringLower(hash.GetHashAndReset())}", input);
    }

    /// <summary>
    /// Takes <paramref name="key"/> for this run of the step: false when it's taken already, by a send still running or one
    /// that succeeded, which a second send would only be answered as.
    /// </summary>
    public bool Take(StepKey key)
    {
        lock (_sent)
        {
            return _sent.Add((key.Scope, key.Operation, key.Key));
        }
    }

    /// <summary>
    /// Gives a key back once its send answered a failure: sent again, it claims the same key, so it's answered what committed
    /// under it, if anything did, or runs.
    /// </summary>
    public void Release(StepKey key)
    {
        lock (_sent)
        {
            _sent.Remove((key.Scope, key.Operation, key.Key));
        }
    }
}

/// <summary>A step that failed: through the job's step unrecorded, then answered as the failure it was.</summary>
internal sealed class StepFailed(Error error) : Exception($"{error.Code}: {error.Message}")
{
    public Error Error { get; } = error;
}

/// <summary>
/// The process's attempt is no longer the one running (it was rescued and runs again elsewhere): the operation it was
/// sending rolled back, and the run ends here.
/// </summary>
internal sealed class AttemptSuperseded(Exception inner) : Exception("The process's attempt was superseded.", inner);

/// <summary>A snoozed run, for the job runner to schedule again.</summary>
internal sealed class ProcessSnoozed(TimeSpan delay, string subject) : Exception($"{subject}'s process snoozed for {delay}.")
{
    public TimeSpan Delay { get; } = delay;
}
