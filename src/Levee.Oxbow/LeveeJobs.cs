using System.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;
using Oxbow;

namespace Levee.Oxbow;

public static partial class LeveeOxbowServiceCollectionExtensions
{
    /// <summary>
    /// Oxbow, enlisted in Levee's unit of work: every insert through the scoped <see cref="IOxbowClient"/> joins the current
    /// operation's transaction, so a job commits or rolls back with the data it belongs to, and an insert outside an
    /// operation is refused. Add the app's own workers to the builder; <see cref="AddLeveeJobs"/> adds operations as jobs.
    /// Oxbow uses the app's registered <c>NpgsqlDataSource</c>.
    /// </summary>
    public static IOxbowBuilder AddLeveeOxbow(this IServiceCollection services, Action<OxbowOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddSingleton(sp => OxbowTables(sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<OxbowOptions>>().Value));
        return services.AddOxbow(o =>
            {
                o.RequireAmbientTransaction = true;
                configure?.Invoke(o);
                // A process that works no queue only enqueues: Levee's own workers mustn't make it refuse the kinds others work.
                if (o.Queues.Count == 0)
                {
                    o.SkipUnknownKindCheck = true;
                }
            })
            .AddTransactionAccessor<LeveeTransactionAccessor>();
    }

    /// <summary>The tables Oxbow's own migrations create, as configured: what it installs, read from its DDL rather than guessed by prefix.</summary>
    private static OwnedRelations OxbowTables(OxbowOptions options) => new(OxbowSchema.GetMigrations(0, OxbowSchema.LatestVersion, options.Schema, options.TablePrefix)
        .SelectMany(m => CreatedTable().Matches(m.Sql).Select(t => t.Groups[1].Value.Contains('.', StringComparison.Ordinal)
            ? t.Groups[1].Value : $"{options.Schema}.{t.Groups[1].Value}"))
        .Distinct(StringComparer.Ordinal)
        .ToArray());

    [System.Text.RegularExpressions.GeneratedRegex(@"create\s+(?:unlogged\s+)?table\s+(?:if\s+not\s+exists\s+)?([a-z0-9_.]+)", System.Text.RegularExpressions.RegexOptions.IgnoreCase)]
    private static partial System.Text.RegularExpressions.Regex CreatedTable();

    /// <summary>
    /// <see cref="IJobs"/>: an operation enqueued as a job, authorized as its caller, run later through the pipeline for them.
    /// With <paramref name="sealSecrets"/>, an operation with <see cref="SecretAttribute"/> inputs may be enqueued too, its
    /// whole input encrypted at rest by Oxbow's args encryption (<c>AddArgsEncryption</c>, Oxbow.DataProtection), which the app
    /// registers with a key ring every node shares. Without it, such an operation is refused.
    /// </summary>
    public static IOxbowBuilder AddLeveeJobs(this IOxbowBuilder oxbow, bool sealSecrets = false)
    {
        ArgumentNullException.ThrowIfNull(oxbow);
        oxbow.AddWorker<OperationJob, OperationJobWorker>();
        oxbow.AddWorker<ProcessJob, ProcessJobWorker>();
        var services = oxbow.Services;
        // Read at first use, once the composition has registered every process.
        oxbow.Services.AddSingleton(_ => new ProcessInputs(services));
        if (sealSecrets)
        {
            oxbow.AddWorker<SealedOperationJob, SealedOperationJobWorker>();
            oxbow.AddWorker<SealedProcessJob, SealedProcessJobWorker>();
        }
        oxbow.Services.AddSingleton(new LeveeJobsOptions(sealSecrets));
        oxbow.Services.AddScoped<IJobs, OxbowJobs>();
        return oxbow;
    }
}

internal sealed class LeveeTransactionAccessor(IAmbientTransaction ambient) : IOxbowTransactionAccessor
{
    public (NpgsqlConnection Connection, NpgsqlTransaction Transaction)? Current =>
        ambient.Current is ({ } connection, { } transaction)
            ? (connection as NpgsqlConnection ?? throw new InvalidOperationException("Oxbow needs the unit of work on Npgsql."),
                transaction as NpgsqlTransaction ?? throw new InvalidOperationException("Oxbow needs the unit of work on Npgsql."))
            : null;
}

internal sealed record LeveeJobsOptions(bool SealSecrets);

/// <summary>
/// Every Levee job is one Oxbow kind: the operation's name, its input as the wire carries it, who it runs for, and the trace
/// that enqueued it, as W3C's traceparent. The trace is infrastructure, so it's beside the input and never in it, and no
/// part of the unique key: the same work enqueued from two requests is one job, keyed as one queued without a trace is.
/// </summary>
[JobKind("levee_operation")]
internal sealed record OperationJob([property: UniqueKey] string Operation, [property: UniqueKey] JsonElement Input, [property: UniqueKey] string Subject,
    [property: UniqueKey] bool System, [property: UniqueKey] string? Scope = null, string? TraceParent = null) : IJobArgs;

/// <summary>The same, for an operation with secret inputs: encrypted at rest, decrypted only to run.</summary>
[JobKind("levee_operation_sealed"), EncryptArgs]
internal sealed record SealedOperationJob([property: UniqueKey] string Operation, [property: UniqueKey] JsonElement Input,
    [property: UniqueKey] string Subject, [property: UniqueKey] bool System, [property: UniqueKey] string? Scope = null, string? TraceParent = null)
    : IJobArgs;

/// <summary>A process: its input's type by name and assembly, its input, who it runs for, where, and the trace that started it.</summary>
[JobKind("levee_process")]
internal sealed record ProcessJob([property: UniqueKey] string Process, [property: UniqueKey] JsonElement Input, [property: UniqueKey] string Subject,
    [property: UniqueKey] bool System, [property: UniqueKey] string? Scope = null, [property: UniqueKey] bool Unscoped = false, string? TraceParent = null)
    : IJobArgs;

[JobKind("levee_process_sealed"), EncryptArgs]
internal sealed record SealedProcessJob([property: UniqueKey] string Process, [property: UniqueKey] JsonElement Input, [property: UniqueKey] string Subject,
    [property: UniqueKey] bool System, [property: UniqueKey] string? Scope = null, [property: UniqueKey] bool Unscoped = false, string? TraceParent = null)
    : IJobArgs;

/// <summary>The trace a job carries from whoever enqueued it to the span that runs it.</summary>
internal static class EnqueuedBy
{
    /// <summary>The current span, as W3C's traceparent: the enqueuing operation's, or whatever the caller runs under.</summary>
    public static string? Current() => Activity.Current is { IdFormat: ActivityIdFormat.W3C } current ? current.Id : null;

    /// <summary>What a job's span links to; none for a job enqueued with no trace, or before one was kept.</summary>
    public static ActivityContext Read(string? traceParent) =>
        ActivityContext.TryParse(traceParent, traceState: null, isRemote: true, out var context) ? context : default;
}

internal sealed class OxbowJobs(IOxbowClient client, Dispatcher dispatcher, CurrentOperation current, LeveeJobsOptions jobs,
    IServiceProvider services) : IJobs
{
    public async Task<Enqueued> StartAsync<TInput>(TInput input, JobOptions? options, CancellationToken ct)
        where TInput : notnull
    {
        ArgumentNullException.ThrowIfNull(input);
        var context = current.Context
            ?? throw new InvalidOperationException("A process is started only from inside an operation, in its transaction.");
        if (services.GetService(typeof(IServiceProviderIsService)) is IServiceProviderIsService known && !known.IsService(typeof(IProcess<TInput>)))
        {
            throw new InvalidOperationException($"No IProcess<{typeof(TInput).Name}> is registered: implement it in Application, where the generated registration finds it.");
        }
        if (context.Scope.ReadOnly)
        {
            throw new InvalidOperationException($"{context.Descriptor.Name} declares only reads, and starting a process is an effect.");
        }
        // Stored and read back on every run: held to the contract language, as a step's result is, so what's read is what was stored.
        if (OperationCatalog.Unreadable(typeof(TInput)) is { } unreadable)
        {
            throw new InvalidOperationException($"{typeof(TInput).Name} can't start a process: it isn't one the job can store and read back: {unreadable}");
        }
        // Taken once, written and read back: what's judged for secrets is what's stored, a sequence read once included.
        var stored = JsonSerializer.SerializeToElement(input, LeveeJson.Options);
        var secret = LeveeJson.FindSecretIn(stored.Deserialize<TInput>(LeveeJson.Options)!, typeof(TInput), LeveeJson.Options);
        if (secret is not null && !jobs.SealSecrets)
        {
            throw new InvalidOperationException(
                $"{typeof(TInput).Name} can't start a process: its input {secret} is a secret, and a process's input is stored. Pass a reference to it, "
                + "or seal them: AddLeveeJobs(sealSecrets: true) with Oxbow's AddArgsEncryption.");
        }
        var (subject, system) = context.Principal switch
        {
            JobPrincipal job => (job.Subject, job.System),
            SystemPrincipal platform => (platform.Subject, true),
            _ => (context.Principal.Subject, false),
        };
        // The scope the starting operation was authorized in: every step runs there, as a caller-scoped job does.
        var scope = context.Scope.Key;
        var unscoped = context.Scope.Unscoped;
        var name = ProcessInputs.NameOf(typeof(TInput));
        var insert = new InsertOptions
        {
            ScheduledAt = options?.RunAt,
            Queue = options?.Queue,
            MaxAttempts = options?.MaxAttempts,
            Unique = options is { Unique: true } ? new UniqueOptions { ByArgs = true, ByState = LiveStates } : null,
        };
        // Sealed whenever jobs seal: its steps' results are sealed with its input, and any step may answer a secret.
        var trace = EnqueuedBy.Current();
        var result = secret is null && !jobs.SealSecrets
            ? await client.InsertAsync(new ProcessJob(name, stored, subject, system, scope, unscoped, trace), insert, ct)
            : await client.InsertAsync(new SealedProcessJob(name, stored, subject, system, scope, unscoped, trace), insert, ct);
        return new Enqueued(result.Job.Id, result.UniqueSkippedAsDuplicate);
    }

    /// <summary>A finished job doesn't block an equal new one: only one still to run does.</summary>
    private static readonly IReadOnlyList<JobState> LiveStates =
        [JobState.Available, JobState.Pending, JobState.Running, JobState.Scheduled, JobState.Retryable];

    public async Task<Result<Enqueued>> EnqueueAsync(IOperation operation, JobOptions? options, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(operation);
        var caller = current.Context?.Principal
            ?? throw new InvalidOperationException("A job is enqueued only from inside an operation, in its transaction.");
        var descriptor = dispatcher.Catalog.Find(operation.GetType())
            ?? throw new ArgumentException($"{operation.GetType().Name} isn't in the catalog.", nameof(operation));
        if (descriptor.Streams)
        {
            throw new InvalidOperationException(
                $"{descriptor.Name} streams, and a job runs an operation that answers once. Enqueue an operation that does the work instead.");
        }
        if (descriptor.Idempotency == Idempotency.None)
        {
            throw new InvalidOperationException(
                $"{descriptor.Name} can't run as a job: jobs run at least once, and it declares that repeating it isn't safe (Idempotency.None).");
        }
        // Taken once, as a typed send's input is: what's judged, authorized and stored is the same input.
        var snapshot = ContractWire.Snapshot(descriptor, operation);
        if (!snapshot.IsSuccess)
        {
            return snapshot.Error;
        }
        var (input, read) = snapshot.Value;
        // By its type and by what its members actually are: an implementation behind an interface may carry the mark.
        var secret = LeveeJson.FindSecretIn(read, descriptor.InputType, LeveeJson.Options);
        if (secret is not null && !jobs.SealSecrets)
        {
            throw new InvalidOperationException(
                $"{descriptor.Name} can't run as a job: its input {secret} is a secret, and job inputs are stored. Pass a reference to it, "
                + "or seal them: AddLeveeJobs(sealSecrets: true) with Oxbow's AddArgsEncryption.");
        }
        // The scope it's authorized in is the one stored: the caller's credentials read once, not again after.
        var authorized = await dispatcher.AuthorizeScopeAsync(read, caller, ct);
        if (!authorized.IsSuccess)
        {
            return authorized.Error;
        }

        var (subject, system) = caller switch
        {
            JobPrincipal job => (job.Subject, job.System),
            SystemPrincipal platform => (platform.Subject, true),
            _ => (caller.Subject, false),
        };
        // A caller-scoped job runs where its caller could: the scope its credentials carried at enqueue.
        var scope = descriptor.CallerScoped ? authorized.Value.Key
            : caller is IScopedPrincipal scoped && !string.IsNullOrWhiteSpace(scoped.ScopeKey) ? scoped.ScopeKey : null;
        var insert = new InsertOptions
        {
            ScheduledAt = options?.RunAt,
            Queue = options?.Queue,
            MaxAttempts = options?.MaxAttempts,
            Unique = options is { Unique: true } ? new UniqueOptions { ByArgs = true, ByState = LiveStates } : null,
        };
        var trace = EnqueuedBy.Current();
        var result = secret is null
            ? await client.InsertAsync(new OperationJob(descriptor.Name, input, subject, system, scope, trace), insert, ct)
            : await client.InsertAsync(new SealedOperationJob(descriptor.Name, input, subject, system, scope, trace), insert, ct);
        return new Enqueued(result.Job.Id, result.UniqueSkippedAsDuplicate);
    }
}

/// <summary>
/// Runs the job's operation through the dispatcher, in a unit of work of its own, as a <see cref="JobPrincipal"/> for whoever
/// enqueued it. A refusal is final (the job is cancelled with it); a transient failure (<see cref="Error.Transient"/>: the
/// store or a vendor unavailable, or a bug) is retried by Oxbow, with its backoff or after the error's own
/// <see cref="Error.RetryAfter"/>, until its attempts run out.
/// </summary>
internal sealed class OperationJobWorker(Dispatcher dispatcher, IEnumerable<IJobPrincipals> principals) : IWorker<OperationJob>
{
    public Task WorkAsync(Job<OperationJob> job, CancellationToken cancellationToken) =>
        Run.OperationAsync(dispatcher, principals, job.Args.Operation, job.Args.Input, job.Args.Subject, job.Args.System, job.Args.Scope,
            EnqueuedBy.Read(job.Args.TraceParent), cancellationToken);
}

internal sealed class SealedOperationJobWorker(Dispatcher dispatcher, IEnumerable<IJobPrincipals> principals) : IWorker<SealedOperationJob>
{
    public Task WorkAsync(Job<SealedOperationJob> job, CancellationToken cancellationToken) =>
        Run.OperationAsync(dispatcher, principals, job.Args.Operation, job.Args.Input, job.Args.Subject, job.Args.System, job.Args.Scope,
            EnqueuedBy.Read(job.Args.TraceParent), cancellationToken);
}

/// <summary>
/// Runs a process as the caller that started it, in its scope: each step it sends is an operation of its own. A snooze runs
/// it again later; an exception is a failed run, retried by Oxbow until its attempts run out.
/// </summary>
internal sealed class ProcessJobWorker(IServiceScopeFactory scopes, Dispatcher dispatcher, IEnumerable<IJobPrincipals> principals, ProcessInputs inputs,
    ILogger<ProcessJobWorker> log) : IWorker<ProcessJob>
{
    public Task WorkAsync(Job<ProcessJob> job, CancellationToken cancellationToken) =>
        Run.ProcessAsync(scopes, dispatcher, principals, inputs, log, job.Args.Process, job.Args.Input, job.Args.Subject, job.Args.System, job.Args.Scope,
            job.Args.Unscoped, job.Attempt, new Attempt(job.StepAsync, job.LockAttemptAsync, Sealed: false), EnqueuedBy.Read(job.Args.TraceParent),
            cancellationToken);
}

internal sealed class SealedProcessJobWorker(IServiceScopeFactory scopes, Dispatcher dispatcher, IEnumerable<IJobPrincipals> principals, ProcessInputs inputs,
    ILogger<SealedProcessJobWorker> log) : IWorker<SealedProcessJob>
{
    public Task WorkAsync(Job<SealedProcessJob> job, CancellationToken cancellationToken) =>
        Run.ProcessAsync(scopes, dispatcher, principals, inputs, log, job.Args.Process, job.Args.Input, job.Args.Subject, job.Args.System, job.Args.Scope,
            job.Args.Unscoped, job.Attempt, new Attempt(job.StepAsync, job.LockAttemptAsync, Sealed: true), EnqueuedBy.Read(job.Args.TraceParent),
            cancellationToken);
}

/// <summary>A process's job attempt: its steps, recorded by Oxbow, and the lock that holds a write to it.</summary>
internal sealed record Attempt(
    Func<string, Func<CancellationToken, Task<string>>, CancellationToken, Task<string>> Step,
    Func<System.Data.Common.DbTransaction, CancellationToken, Task> Lock,
    bool Sealed);

/// <summary>
/// The inputs of every registered process, by the name a job stores: a stored name resolves to one of these or to nothing,
/// so no type is ever loaded from what the queue holds.
/// </summary>
internal sealed class ProcessInputs(IServiceCollection services)
{
    private readonly Lazy<Dictionary<string, Func<IServiceProvider, object, ProcessContext, CancellationToken, Task>>> _runs = new(() =>
        services
            .Select(d => d.ServiceType)
            .Where(t => t.IsGenericType && t.GetGenericTypeDefinition() == typeof(IProcess<>))
            .Select(t => t.GenericTypeArguments[0])
            .Distinct()
            .ToDictionary(NameOf, input => typeof(Run).GetMethod(nameof(Run.StepAsync), System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!
                .MakeGenericMethod(input)
                .CreateDelegate<Func<IServiceProvider, object, ProcessContext, CancellationToken, Task>>(), StringComparer.Ordinal));

    public static string NameOf(Type input) => $"{input.FullName}, {input.Assembly.GetName().Name}";

    public Type? Find(string name) => _runs.Value.ContainsKey(name) ? Type.GetType(name, throwOnError: false) : null;

    public Func<IServiceProvider, object, ProcessContext, CancellationToken, Task> RunOf(string name) => _runs.Value[name];
}

internal static partial class Run
{
    public static async Task ProcessAsync(IServiceScopeFactory scopes, Dispatcher dispatcher, IEnumerable<IJobPrincipals> principals, ProcessInputs inputs,
        ILogger log, string process, JsonElement input, string subject, bool system, string? scope, bool unscoped, int attempt, Attempt current,
        ActivityContext startedBy, CancellationToken ct)
    {
        var type = inputs.Find(process) ?? throw new JobCancelException($"No process takes {process}: renamed or removed since it was started.");
        // A run is no dispatched call, so its span is here: each step it sends is a child, and the run links to what started it.
        var before = Activity.Current;
        var activity = Telemetry.Start(type.Name, Telemetry.Links(startedBy), before, log);
        activity?.SetTag(Telemetry.Tag.Process, type.FullName);
        try
        {
            var job = new JobPrincipal(subject, system, scope);
            var principal = principals.FirstOrDefault() is { } restore ? await restore.RestoreAsync(job, ct) : job;
            if (principal.Subject != subject)
            {
                throw new JobCancelException($"Restored as {principal.Subject}, not {subject}, who started it.");
            }
            // This run's own copy: an IJobPrincipals that hands every run of one user the same object would otherwise let a
            // later run's confinement replace this one's.
            principal = principal with { };
            // Held to where it was started, the platform's work aside, whichever way the principal reaches the dispatcher.
            if (scope is not null || unscoped)
            {
                Dispatcher.Confine(principal, new WorkScope(scope, ReadOnly: false) { Unscoped = unscoped });
            }
            // Each write the run sends, through its context or a helper it hands the principal to, is held to this attempt, so a
            // run the rescuer has since taken over can't commit one.
            async Task Lock(IServiceProvider services, CancellationToken token)
            {
                var (_, transaction) = services.GetRequiredService<IAmbientTransaction>().Current
                    ?? throw new InvalidOperationException("A process's write has no transaction to hold to its attempt.");
                try
                {
                    await current.Lock(transaction, token);
                }
                catch (JobAttemptSupersededException superseded)
                {
                    throw new AttemptSuperseded(superseded);
                }
            }
            Dispatcher.HoldToAttempt(principal, Lock);
            // A failure of an operation that can't run again (one that acted outside the platform, not declared harmless to
            // repeat) is answered to the run, which may carry on; but it's the process's last run, since the next starts from
            // the top and would send it again.
            var last = new LastRun();
            Dispatcher.EndRunsOn(principal, last.Met);
            var context = new ProcessContext(principal, scope, attempt, dispatcher, current.Step, current.Sealed);
            var value = input.Deserialize(type, LeveeJson.Options)
                ?? throw new JobCancelException($"{type.Name}'s stored input is empty.");
            // Its scope's disposal is the run's too, so it's decided only once both are over: a cleanup that throws can't turn a
            // last run into a retry, nor hide that the attempt was superseded.
            Exception? ran = null;
            var services = scopes.CreateAsyncScope();
            try
            {
                await inputs.RunOf(process)(services.ServiceProvider, value, context, ct);
            }
            catch (Exception e)
            {
                ran = e;
            }
            try
            {
                await services.DisposeAsync();
            }
            catch (Exception e)
            {
                LogCleanupFailed(log, e, type.Name);
            }
            if (Ending(ran, last.Reason) is { } ending)
            {
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(ending);
            }
        }
        finally
        {
            Telemetry.Stop(activity, before, log);
        }
    }

    /// <summary>
    /// What Oxbow is told of a process's run, from how it ran (<paramref name="ran"/>: null when it returned): null when it's
    /// done. A run whose attempt was superseded is its rescuer's, whatever else happened; one that met a failure that can't run
    /// again (<paramref name="last"/>) and didn't return is cancelled; a snooze runs it later; any other failure is retried. A
    /// run's cleanup decides nothing: one that returned is done, since running it again would send again what it sent.
    /// </summary>
    internal static Exception? Ending(Exception? ran, string? last) => ran switch
    {
        null => null,
        // Oxbow's own, so it ignores this attempt from here: its rescuer's run is the process now.
        AttemptSuperseded superseded => superseded.InnerException!,
        _ when last is not null => new JobCancelException(last, ran),
        ProcessSnoozed snoozed => new JobSnoozeException(snoozed.Delay),
        _ => ran,
    };

    /// <summary>Why a failure of <paramref name="operation"/> isn't run again (<see cref="OperationDescriptor.MayRunAgain"/>).</summary>
    internal static string NotAgain(OperationDescriptor operation) =>
        (operation.Effects & Effects.External) != 0
            ? $"{operation.Name} acts outside the platform and doesn't declare a repeat harmless (Idempotency.Idempotent), so what it did there may have happened"
            : $"{operation.Name} declares that repeating it isn't safe (Idempotency.None), and what it wrote may have committed";

    // Awaited inside, so a process that snoozes or throws before its first await fails its task, not its caller.
    internal static async Task StepAsync<TInput>(IServiceProvider services, object input, ProcessContext context, CancellationToken ct)
        where TInput : notnull =>
        await services.GetRequiredService<IProcess<TInput>>().RunAsync((TInput)input, context, ct);

    public static async Task OperationAsync(Dispatcher dispatcher, IEnumerable<IJobPrincipals> principals, string operation, JsonElement input,
        string subject, bool system, string? scope, ActivityContext enqueuedBy, CancellationToken ct)
    {
        var job = new JobPrincipal(subject, system, scope);
        var principal = principals.FirstOrDefault() is { } restore ? await restore.RestoreAsync(job, ct) : job;
        // It runs as whoever enqueued it, where they were: a lookup that now finds them elsewhere (a session switched tenant)
        // doesn't move the queued work there.
        if (principal.Subject != subject)
        {
            throw new JobCancelException($"Restored as {principal.Subject}, not {subject}, who enqueued it.");
        }
        // The dispatcher compares the scope it reads, once, with the one stored, and refuses a caller-scoped job moved elsewhere.
        var result = await dispatcher.SendJsonAsync(operation, input, principal, scope, enqueuedBy, ct);
        if (!result.IsSuccess)
        {
            throw Ending(result.Error, dispatcher.Catalog.Find(operation));
        }
    }

    /// <summary>
    /// What Oxbow is told of a job whose operation failed: a refusal is final; a transient failure is retried, after the cause's
    /// own wait when it names one, only as far as the operation declares a repeat safe, since its writes in the platform rolled
    /// back and what it did outside may have happened.
    /// </summary>
    internal static Exception Ending(Error error, OperationDescriptor? operation)
    {
        var refusal = $"{error.Code}: {error.Message}";
        return error switch
        {
            { Transient: false } => new JobCancelException(refusal),
            _ when operation is { MayRunAgain: false } => new JobCancelException($"{refusal} ({NotAgain(operation)}: it isn't tried again)"),
            { RetryAfter: { } after } => new JobRetryException(after, refusal),
            _ => new OperationUnavailableException(refusal),
        };
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Disposing the services of a run of {Process} failed; the run's own outcome stands")]
    private static partial void LogCleanupFailed(ILogger logger, Exception exception, string process);
}

internal sealed class OperationUnavailableException(string message) : Exception(message);

/// <summary>Why a process's run is its last, once one of its sends met a failure that can't run again; the first such wins.</summary>
internal sealed class LastRun
{
    private string? _reason;

    public string? Reason => Volatile.Read(ref _reason);

    public void Met(OperationDescriptor operation, Error error) =>
        Interlocked.CompareExchange(ref _reason, $"{error.Code}: {error.Message} ({Run.NotAgain(operation)}: the process isn't run again)", null);
}
