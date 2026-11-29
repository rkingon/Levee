using System.Diagnostics.CodeAnalysis;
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
    Shape = "A process: an IProcess<TInput> in Application, started with IJobs.StartAsync, each step a ProcessContext.StepAsync recorded once it succeeds, so a rerun resumes. Each step sends an operation, which commits on its own; a step may still run twice, so a vendor call in one takes an idempotency key.",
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

    // dispatcher: what it sends through, as its principal, which holds it to its scope and its attempt; step: runs a step whose
    // result is recorded under its name, or answers the one recorded (the job's own); sealedResults: whether what it records
    // is sealed at rest, as a sealed process's input is.
    internal ProcessContext(Principal principal, string? scope, int attempt, Dispatcher dispatcher,
        Func<string, Func<CancellationToken, Task<string>>, CancellationToken, Task<string>> step, bool sealedResults)
    {
        Principal = principal;
        Scope = scope;
        Attempt = attempt;
        _dispatcher = dispatcher;
        _step = step;
        _sealed = sealedResults;
    }

    /// <summary>The caller that started it, restored.</summary>
    public Principal Principal { get; }

    /// <summary>The scope it was started in; null for the platform's.</summary>
    public string? Scope { get; }

    /// <summary>Which attempt this is, from 1: a failed run is retried with the next. A snooze isn't an attempt, so a process that snoozes knows where it is from its own state, not from this.</summary>
    public int Attempt { get; }

    /// <summary>
    /// Sends <paramref name="operation"/> through the pipeline as the process's caller, in its scope: one step, committed on its
    /// own. A process runs at least once, so it sends only what may run again: an operation declaring
    /// <see cref="Idempotency.None"/> is a bug, answered <c>internal</c> before its handler runs.
    /// </summary>
    public Task<Result<TResult>> SendAsync<TResult>(IOperation<TResult> operation, CancellationToken ct) => _dispatcher.SendAsync(operation, Principal, ct);

    /// <summary>
    /// One step of the process, recorded under <paramref name="name"/> once it succeeds: a later run (after a failed attempt,
    /// a snooze, a rescue) gets the recorded result back instead of running it again, so a process written from the top
    /// resumes where it was. A failure records nothing, so the next run tries it again. At least once: a run that dies after
    /// the step acted but before its result was recorded runs it again, so a vendor call takes an idempotency key.
    /// </summary>
    /// <param name="name">What the step does, unique in the process: its result's identity, so renaming it runs it again.</param>
    /// <param name="run">The step: an operation sent (<see cref="SendAsync{TResult}"/>), or a port's call.</param>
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
            throw new InvalidOperationException(Unsealed(name, declared));
        }
        try
        {
            var recorded = await _step(name, async token =>
            {
                var result = await run(token).ConfigureAwait(false);
                if (!result.IsSuccess)
                {
                    throw new StepFailed(result.Error);
                }
                // Written once, then read back from what was written: one its type can't read again (a choice's subtype it
                // doesn't name), or null, is refused here rather than recorded for good, and answered on every run.
                var wire = JsonSerializer.SerializeToUtf8Bytes(result.Value, LeveeJson.Options);
                _ = Read<T>(name, wire);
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
            ?? throw new InvalidOperationException($"Step {step} answered null, which a step never does: its result is what every later run reads.");

    private static string Unsealed(string step, string secret) =>
        $"Step {step}'s result {secret} is a secret, and a step's result is stored. Return a reference to it, "
        + "or seal them: AddLeveeJobs(sealSecrets: true) with Oxbow's AddArgsEncryption.";

    /// <summary>Ends this run and runs the process again after <paramref name="delay"/>, from the top.</summary>
    [DoesNotReturn]
    public void Snooze(TimeSpan delay) => throw new ProcessSnoozed(delay, Principal.Subject);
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
