using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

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
[Brief("Work that runs for minutes (a report, a search), or resumes where it stopped (an agent's turn, a backfill)",
    Shape = "An IProcess<TInput> in Application, started by IJobs.StartAsync, each step a ProcessContext.StepAsync recorded on success, so a rerun resumes. A vendor's send: an Effects.External operation the step sends, keyed from the process's input.",
    Index = "an `IProcess<TInput>`, started with `IJobs.StartAsync`",
    Doc = "docs/jobs.md#Long-running work")]
[Brief("A nightly run over thousands of rows, or every row recomputed without flooding the queue",
    Shape = "An Oxbow periodic job (AddPeriodicJob, in Composition) whose worker sends an internal platform operation as a SystemPrincipal, starting an IProcess<TInput> per tenant, each retrying and resuming alone. Never a hosted loop, which runs on every node.",
    Index = "Oxbow's `AddPeriodicJob` starting an `IProcess<TInput>` per tenant",
    Doc = "docs/jobs.md#Scheduled work")]
public interface IProcess<in TInput>
    where TInput : notnull
{
    Task RunAsync(TInput input, ProcessContext context, CancellationToken ct);
}

/// <summary>Who a process runs as and where, and its one way into the app.</summary>
[Brief("Work outside the platform that runs for minutes (a CLI, a build, a model's loop)",
    Shape = "A port marked [Port(RunsLong = true)], each method taking a CancellationToken; called only from a process: await context.LongStepAsync<YourPort, YourResult>(\"<your-step>\", (port, ct) => port.<YourCall>(<YourArguments>, ct), ct). Never from a handler.",
    Index = "`[Port(RunsLong = true)]`, called from `context.LongStepAsync`",
    Doc = "docs/jobs.md#A step that runs for minutes")]
public sealed class ProcessContext
{
    private readonly Dispatcher _dispatcher;
    private readonly Func<string, Func<CancellationToken, Task<string>>, CancellationToken, Task<string>> _step;
    private readonly bool _sealed;
    private readonly ProcessRun? _run;
    private readonly Func<CancellationToken, Task>? _heartbeat;
    private readonly LongSteps? _long;

    // dispatcher: what it sends through, as its principal, which holds it to its scope and its attempt; step: runs a step whose
    // result is recorded under its name, or answers the one recorded (the job's own); sealedResults: whether what it records
    // is sealed at rest, as a sealed process's input is; run: what keys the writes its steps send, null where nothing does;
    // longSteps: what a long step needs of the run, null where none may run.
    internal ProcessContext(Principal principal, string? scope, int attempt, Dispatcher dispatcher,
        Func<string, Func<CancellationToken, Task<string>>, CancellationToken, Task<string>> step, bool sealedResults, ProcessRun? run = null,
        Func<CancellationToken, Task>? heartbeat = null, LongSteps? longSteps = null)
    {
        Principal = principal;
        Scope = scope;
        Attempt = attempt;
        _dispatcher = dispatcher;
        _step = step;
        _sealed = sealedResults;
        _run = run;
        _heartbeat = heartbeat;
        _long = longSteps;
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
    public Task<Result<T>> StepAsync<T>(string name, Func<CancellationToken, Task<Result<T>>> run, CancellationToken ct)
        where T : notnull
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(run);
        if (!_sealed && LeveeJson.FindSecret(typeof(T), LeveeJson.Options) is { } declared)
        {
            throw new InvalidOperationException(ProcessChecks.StepSecret.Format(name, declared));
        }
        if (_run is not { } processRun || _long is not { } steps)
        {
            return RecordAsync(name, run, ct);
        }
        // What a port the callback calls reports is the process's, until the callback returns.
        return RecordAsync(name, async token =>
        {
            using (StepMetering.Enter(new StepMetering(Principal, steps.Scope, steps.Process, name, processRun)))
            {
                return await run(token).ConfigureAwait(false);
            }
        }, ct);
    }

    /// <summary>
    /// A step that runs for minutes outside the platform (a CLI, a build, a model's loop): <paramref name="run"/> calls
    /// <typeparamref name="TPort"/>, a port marked <see cref="PortAttribute.RunsLong"/>, whose adapter is resolved for this step
    /// alone and disposed as it ends. Recorded as <see cref="StepAsync{T}"/> is, so a later run gets its result back and doesn't
    /// call the port again; and a write it sends (<see cref="SendAsync{TResult}"/>) is keyed by it, as a step's is. No transaction
    /// is open while it runs. It tells the queue the run is alive as it goes, so a node that dies mid-step stops telling it and
    /// the run is rescued, and it's cancelled with the run (its timeout, the node's shutdown), whatever <paramref name="ct"/> is.
    /// A run that's rescued may call the port again while the first still runs, and either's result may be the one recorded: what
    /// it does outside is keyed, or harmless to do twice. Its result never carries a <see cref="SecretAttribute"/>, sealed or not.
    /// </summary>
    /// <param name="name">What the step does, unique in the process: its result's identity, so renaming it runs it again.</param>
    /// <param name="run">The step: the port's call, handed the port and the step's token.</param>
    /// <param name="ct">Linked with the run's own.</param>
    public async Task<Result<T>> LongStepAsync<TPort, T>(string name, Func<TPort, CancellationToken, Task<Result<T>>> run, CancellationToken ct)
        where TPort : class
        where T : notnull
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(run);
        // A handler handed this context would hold its transaction open for the whole run.
        if (AmbientOperation.InCall)
        {
            throw new InvalidOperationException(ProcessChecks.LongStepInCall.Format(name, typeof(TPort).Name));
        }
        var port = typeof(TPort).GetCustomAttributes(typeof(PortAttribute), inherit: false).OfType<PortAttribute>().FirstOrDefault();
        if (port is not { RunsLong: true })
        {
            throw new InvalidOperationException(ProcessChecks.LongStepUnmarked.Format(name, typeof(TPort).Name));
        }
        if (port.Many)
        {
            throw new InvalidOperationException(ProcessChecks.LongStepMany.Format(name, typeof(TPort).Name));
        }
        if (typeof(TPort).GetInterfaces().Any(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IRepository<>)))
        {
            throw new InvalidOperationException(ProcessChecks.LongStepRepository.Format(name, typeof(TPort).Name));
        }
        // Sealed or not: a long step's adapter is where a credential is opened, and what it answers is kept for every later run.
        if (LeveeJson.FindSecret(typeof(T), LeveeJson.Options) is { } declared)
        {
            throw new InvalidOperationException(ProcessChecks.LongStepSecret.Format(name, declared));
        }
        if (_long is not { } steps || _run is not { } processRun)
        {
            throw new InvalidOperationException($"Long step {name} runs in a process whose run can't resolve its port or hold it to its attempt.");
        }
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, steps.Ran);
        LongStep? step = null;
        try
        {
            return await RecordAsync(name, RunLongAsync, linked.Token, wire => step?.Carried(wire)).ConfigureAwait(false);
        }
        finally
        {
            step?.Forget();
        }

        async Task<Result<T>> RunLongAsync(CancellationToken token)
        {
            // Alive from before its adapter is made until after it's disposed: a slow constructor or shutdown is the step's too.
            using var beating = CancellationTokenSource.CreateLinkedTokenSource(token);
            var heartbeats = BeatAsync(steps.HeartbeatEvery, beating.Token);
            try
            {
                await using var services = OwnedScope.Of(steps.Services.GetRequiredService<IServiceScopeFactory>(), steps.Log, name);
                var adapter = services.ServiceProvider.GetRequiredService<TPort>();
                var entered = LongStep.Enter(new LongStep(Principal, steps.Scope, typeof(TPort), adapter, name, processRun, token) { Holds = steps.Holds, Process = steps.Process });
                step = entered;
                try
                {
                    return await run(adapter, token).ConfigureAwait(false);
                }
                finally
                {
                    entered.End();
                }
            }
            finally
            {
                await beating.CancelAsync().ConfigureAwait(false);
                await heartbeats.ConfigureAwait(false);
            }
        }
    }

    /// <summary>Tells the queue the run is alive every <paramref name="every"/>, until <paramref name="ct"/> ends it.</summary>
    private async Task BeatAsync(TimeSpan every, CancellationToken ct)
    {
        if (_heartbeat is null)
        {
            return;
        }
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(every, ct).ConfigureAwait(false);
                await _heartbeat(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return;
            }
            // A heartbeat that fails (the database unreachable for a moment) is tried again next time: missing one at worst lets
            // the rescuer take a run that's alive, whose writes its attempt's lock then refuses.
            catch (Exception)
            {
            }
        }
    }

    // refused: why what's about to be recorded may not be, or null; run on the very bytes that are.
    private async Task<Result<T>> RecordAsync<T>(string name, Func<CancellationToken, Task<Result<T>>> run, CancellationToken ct,
        Func<byte[], string?>? refused = null)
        where T : notnull
    {
        // Before it acts: a step whose result can't be recorded, or read back once it is, would act again on every run.
        if (OperationCatalog.Unreadable(typeof(T)) is { } unreadable)
        {
            throw new InvalidOperationException($"Step {name}'s result {typeof(T).Name} isn't one a step can record and read back: {unreadable}");
        }
        // Its partition found ended at a unit's open: no step follows it, recorded or not.
        if (_run?.Ended is { } ended)
        {
            return ended;
        }
        try
        {
            var recorded = await _step(name, async token =>
            {
                // Set in this lambda's own context: whatever it runs, and only that, sends as this step.
                ProcessStep.Current = _run is null ? null : new ProcessStep(_run, name);
                await UnendedAsync(name, token).ConfigureAwait(false);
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
                if (refused?.Invoke(wire) is { } carried)
                {
                    throw new InvalidOperationException(ProcessChecks.LongStepHanded.Format(name, carried));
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
    /// Before a step acts: where its partition has ended, it fails as the ending, so a callback that reaches outside the store
    /// with no unit's fence to meet (a port's read, a long step's call) doesn't follow another across the ending. A read that
    /// fails snoozes the run, spending no attempt: it's never taken for the ending, nor for an attempt of the process's.
    /// </summary>
    private async Task UnendedAsync(string name, CancellationToken ct)
    {
        if (_run is not { Partition: not null } run || _long?.Scope is not { } held)
        {
            return;
        }
        Error? ended;
        try
        {
            ended = await _dispatcher.PartitionEndedAsync(Principal, held, ct).ConfigureAwait(false);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            ProcessLog.PartitionUnread(_long.Log, e, name, run.Partition);
            run.ReadFailed();
            throw new ProcessSnoozed(PartitionUnread, Principal.Subject);
        }
        // Read again as the callback's let in: a send beside this step may have met the ending since this one's read.
        if ((ended ?? run.Ended) is { } refused)
        {
            throw new StepFailed(refused);
        }
    }

    /// <summary>How long a run whose partition couldn't be read waits before it's run again.</summary>
    internal static readonly TimeSpan PartitionUnread = TimeSpan.FromSeconds(30);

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
    /// again on its own; a long step (<see cref="LongStepAsync{TPort, T}"/>) heartbeats as it runs. It doesn't extend the run's timeout (<see cref="JobOptions.Timeout"/>). Throttled: call it as often as
    /// is convenient.
    /// </summary>
    public Task HeartbeatAsync(CancellationToken ct) => _heartbeat?.Invoke(ct) ?? Task.CompletedTask;

    /// <summary>Ends this run and runs the process again after <paramref name="delay"/>, from the top.</summary>
    [DoesNotReturn]
    public void Snooze(TimeSpan delay) => throw new ProcessSnoozed(delay, Principal.Subject);
}

/// <summary>
/// What a process's run hands its long steps: its name (its input's type, or a held socket's source: what a billed send from
/// a step records and meters), its services, where it's held, its token, and how often it tells the queue it's alive.
/// </summary>
internal sealed record LongSteps(string Process, IServiceProvider Services, WorkScope? Scope, TimeSpan HeartbeatEvery, ILogger Log, CancellationToken Ran)
{
    /// <summary>The one connection its steps' credentials are read from (a held socket's root and key); null where any may be.</summary>
    public (Type Root, Guid Key)? Holds { get; init; }
}

/// <summary>
/// The long step running (<see cref="ProcessContext.LongStepAsync{TPort, T}"/>), flowing with what its port's call runs: what a
/// credential is opened for, in a short read of its own, for exactly this step. That read holds itself to the attempt as a
/// process's write does (<see cref="ProcessRun.Enlist"/>, which throws <see cref="AttemptSuperseded"/> once a rescuer has taken
/// the run), and opens it only into <see cref="Adapter"/>, the instance resolved for this step. Never one inside a call the step
/// sent, nor once the step has ended, however it ended.
/// </summary>
internal sealed class LongStep(Principal caller, WorkScope? scope, Type port, object adapter, string step, ProcessRun run, CancellationToken token)
{
    private static readonly AsyncLocal<LongStep?> Ambient = new();

    // Shorter than this, a handed secret is only refused where a recorded string is it whole: it can't be told from ordinary text.
    private const int Embedded = 8;

    // Ended rather than unset: a task the adapter left running captured the AsyncLocal's value, and would otherwise go on presenting it.
    private volatile bool _ended;

    // Never disposed: a handover still waiting holds its token, and only cancelling it is what ends that wait.
    private readonly CancellationTokenSource _live = CancellationTokenSource.CreateLinkedTokenSource(token);

    private readonly List<(string Member, string Value)> _handed = [];

    /// <summary>
    /// The long step running here; null in a call it sent (a handler, a check), in work Levee detached from it, once it's been
    /// cancelled (its run's timeout, the node's shutdown), and once it's ended.
    /// </summary>
    public static LongStep? Current => Ambient.Value is { Running: true } current && !AmbientOperation.InCall
        ? current
        : null;

    /// <summary>Who the process runs as: the instance its run restored, its credential's limits and confinement on it.</summary>
    public Principal Caller { get; } = caller;

    /// <summary>Where it's held: a tenant's, no one's (<see cref="WorkScope.Unscoped"/>), or null for the platform's.</summary>
    public WorkScope? Scope { get; } = scope;

    /// <summary>The port marked <see cref="PortAttribute.RunsLong"/> the step calls.</summary>
    public Type Port { get; } = port;

    /// <summary>The adapter resolved for this step alone.</summary>
    public object Adapter { get; } = adapter;

    /// <summary>The adapter's name (<see cref="AdapterAttribute"/>); null for an unnamed one.</summary>
    public string? AdapterName { get; } = adapter.GetType().GetCustomAttributes(typeof(AdapterAttribute), inherit: false).OfType<AdapterAttribute>().FirstOrDefault()?.Name;

    /// <summary>The step's name in its process.</summary>
    public string Step { get; } = step;

    /// <summary>Its process's name, as a billed send from it is recorded and metered: its input's type, or a held socket's source.</summary>
    public required string Process { get; init; }

    /// <summary>Who a vendor's send from it is metered as: its process's caller, where it's held, entered as a process.</summary>
    public ProviderCaller Metered => new(Caller, Scope ?? new WorkScope(null, ReadOnly: false), Process, Entry.Process, Dispatcher.CredentialOf(Caller));

    /// <summary>
    /// Its process's run, whose <see cref="ProcessRun.Enlist"/> holds a transaction to the attempt: run first in a short
    /// transaction of the credential's own, never a read unit's (whose <c>SET TRANSACTION READ ONLY</c> refuses the attempt's
    /// lock), which reads only the credential and ends before the adapter goes on.
    /// </summary>
    public ProcessRun Run { get; } = run;

    /// <summary>The step's token: the run's, and the process's own, linked.</summary>
    public CancellationToken Token { get; } = token;

    /// <summary>The one connection a credential is handed from in it (a held socket's root and key); null where any its caller reads may be.</summary>
    public (Type Root, Guid Key)? Holds { get; init; }

    /// <summary>The step's token, cancelled too as the step ends: what a credential's handover waits on, and is handed on.</summary>
    public CancellationToken Live => _live.Token;

    /// <summary>Whether it's still the step running: not ended, not cancelled.</summary>
    public bool Running => !_ended && !Token.IsCancellationRequested;

    /// <summary>The secret members a credential handed in it opened to, which what it answers may not carry, until it's recorded.</summary>
    public void Hand(IEnumerable<(string Member, string Value)> secrets)
    {
        lock (_handed)
        {
            _handed.AddRange(secrets);
        }
    }

    /// <summary>
    /// The handed member <paramref name="wire"/> carries, or null: any of its strings or names that is a handed secret whole, or,
    /// for a secret long enough to be told from ordinary text, holds it.
    /// </summary>
    public string? Carried(byte[] wire)
    {
        lock (_handed)
        {
            if (_handed.Count == 0)
            {
                return null;
            }
            using var written = System.Text.Json.JsonDocument.Parse(wire);
            return Find(written.RootElement);
        }

        string? Find(System.Text.Json.JsonElement at)
        {
            switch (at.ValueKind)
            {
                case System.Text.Json.JsonValueKind.String:
                    return Holds(at.GetString()!);
                case System.Text.Json.JsonValueKind.Array:
                    return at.EnumerateArray().Select(Find).FirstOrDefault(f => f is not null);
                case System.Text.Json.JsonValueKind.Object:
                    // A dictionary's keys are its data: a name is looked at as a string is.
                    return at.EnumerateObject().Select(p => Holds(p.Name) ?? Find(p.Value)).FirstOrDefault(f => f is not null);
                default:
                    return null;
            }
        }

        string? Holds(string text) => _handed.FirstOrDefault(h => text == h.Value
            || (h.Value.Length >= Embedded && text.Contains(h.Value, StringComparison.Ordinal))).Member;
    }

    /// <summary>Drops what was handed, once what the step answers is recorded or refused.</summary>
    public void Forget()
    {
        lock (_handed)
        {
            _handed.Clear();
        }
    }

    public static LongStep Enter(LongStep step)
    {
        Ambient.Value = step;
        return step;
    }

    /// <summary>Runs <paramref name="work"/> with no long step current, for work Levee starts that acts for no step.</summary>
    internal static T Without<T>(Func<T> work)
    {
        var outer = Ambient.Value;
        Ambient.Value = null;
        try
        {
            return work();
        }
        finally
        {
            Ambient.Value = outer;
        }
    }

    public void End()
    {
        _ended = true;
        _live.Cancel();
    }
}

/// <summary>
/// What a page of a walk answers (<see cref="ProcessContext.EachPageAsync{TCursor, TPage}"/>): how many jobs it queued, the
/// cursor past its last root, and whether it was the last page. The page operation's result, a record of the app's, implements
/// it with its own members (<c>record EstimatesQueued(int Queued, Guid Next, bool Done) : IPageQueued&lt;Guid&gt;</c>).
/// </summary>
[Brief("A nightly run over thousands of rows, or every row recomputed without flooding the queue",
    Shape = "A process paging the rows: context.EachPageAsync(\"<your-walk>\", <start>, after => new <YourPage>(after), ct), each page an operation enqueuing a job per root past the cursor (Unique: true), answering an IPageQueued<TCursor>. Never one operation reading every row, or enqueuing outside a step.",
    Index = "`context.EachPageAsync(...)` in a process, each page answering an `IPageQueued<TCursor>`",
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

    /// <summary>
    /// The partition a job's process is held to, whose ending ends the run; null for a run held to none (the platform's, no
    /// one's) and for a delivery's.
    /// </summary>
    public string? Partition { get; init; }

    private Error? _ended;

    private int _unread;

    /// <summary>
    /// Whether a step couldn't read its partition: the run then snoozes as it ends, whatever its body made of the step's snooze,
    /// so a read that failed never lets it complete past the step, nor spends an attempt.
    /// </summary>
    public bool Unread => Volatile.Read(ref _unread) == 1;

    public void ReadFailed() => Volatile.Write(ref _unread, 1);

    /// <summary>Its partition's ending, once a unit's open there found it committed: every later send and step is answered it.</summary>
    public Error? Ended => Volatile.Read(ref _ended);

    /// <summary>
    /// A unit's open at <paramref name="scope"/> refused: where it's this run's partition, ended, nothing of the run follows.
    /// Only an open's refusal says so: its fence reads the tombstone only once the ending has committed, where a handler may
    /// answer the same code, and the ending's own marker refuses a writer beside it before it commits.
    /// </summary>
    public void Opened(WorkScope scope, Error refused)
    {
        if (Partition is not null && scope.Partition == Partition && refused.Code == LeveeErrors.PartitionEnded)
        {
            Interlocked.CompareExchange(ref _ended, refused, null);
        }
    }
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

internal static partial class ProcessLog
{
    [LoggerMessage(Level = LogLevel.Warning, Message = "Process step {Step} couldn't read whether its partition {Partition} was ended: the run snoozes and tries again")]
    public static partial void PartitionUnread(ILogger logger, Exception exception, string step, string partition);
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
