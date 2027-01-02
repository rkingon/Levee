using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Npgsql;
using Oxbow;

namespace Levee.Oxbow;

[Brief("Work after a commit (an email, a vendor call, an integration event)",
    Shape = "AddLeveeOxbow(jobs, o => o.Queues[\"default\"] = ...).AddLeveeJobs() where the app composes, jobs the jobs role's data source (LeveeDataSource.Create(configuration, environment, \"jobs\")), not the app's; some process works every queue the jobs name.",
    Index = "`AddLeveeOxbow(jobs, o => ...).AddLeveeJobs()` where the app composes",
    Doc = "docs/jobs.md#Which process works which queue")]
public static partial class LeveeOxbowServiceCollectionExtensions
{
    /// <summary>
    /// Oxbow, enlisted in Levee's unit of work: every insert through Levee's <see cref="IJobs"/> joins the current operation's
    /// transaction, as the app's role, so a job commits or rolls back with the data it belongs to, and an insert outside an
    /// operation is refused. The app's role only enqueues, and sees only what its own transaction enqueued; Oxbow works the
    /// queue as the jobs role, on <paramref name="jobs"/>. <see cref="AddLeveeJobs"/> adds operations as jobs.
    /// </summary>
    /// <param name="jobs">The jobs role's data source (<c>LeveeDataSource.Create(configuration, environment, "jobs")</c>), never the app's: a login of its own,
    /// granted by <c>dotnet levee db grants &lt;app_role&gt; --jobs-role &lt;jobs_role&gt;</c>. Null in a process that works
    /// no queue and no periodic job, which then holds no credential that reaches the queue.</param>
    public static IOxbowBuilder AddLeveeOxbow(this IServiceCollection services, Func<IServiceProvider, NpgsqlDataSource>? jobs,
        Action<OxbowOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        OxbowSpans.Listen();
        // Enqueuing alone needs no jobs role: Oxbow reads its schema's version on the app's, and runs nothing.
        services.AddKeyedSingleton(LeveeOxbow.JobsDataSource, (sp, _) => Connected(jobs, sp));
        services.AddSingleton(new LeveeOxbowRoles(Works: jobs is not null));
        services.AddScoped<PlatformEnqueue>();
        // Whichever it resolves to: without one of its own, the unkeyed data source, which needn't be the app's context's.
        HeldConnection.Add(services, new HeldConnection(LeveeOxbow.JobsDataSource, jobs is null ? "Oxbow's data source, the app's role's" : "Oxbow's data source, the jobs role's",
            sp => sp.GetRequiredKeyedService<NpgsqlDataSource>(LeveeOxbow.JobsDataSource) is var source ? new HeldDatabase(source, source.ConnectionString) : null));
        services.AddSingleton(sp => OxbowTables(sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<OxbowOptions>>().Value,
            () => sp.GetService<JobEndsUsed>()?.Discarding ?? []));
        // Before any hosted service starts, Oxbow's included, which would otherwise work the queue as whatever role it was handed.
        StartChecks.Add(services, new JobsRoleAtStart());
        StartChecks.Add(services, new JobsListenAtStart());
        if (jobs is not null)
        {
            services.AddHealthChecks();
            services.TryAddEnumerable(ServiceDescriptor.Singleton<Microsoft.Extensions.Options.IPostConfigureOptions<Microsoft.Extensions.Diagnostics.HealthChecks.HealthCheckServiceOptions>, QueueHealthChecks>());
        }
        return services.AddOxbow(o =>
            {
                o.RequireAmbientTransaction = true;
                configure?.Invoke(o);
                o.DataSourceServiceKey = LeveeOxbow.JobsDataSource;
                // A process that works no queue only enqueues: Levee's own workers mustn't make it refuse the kinds others work.
                if (o.Queues.Count == 0)
                {
                    o.SkipUnknownKindCheck = true;
                }
            })
            .AddTransactionAccessor<LeveeTransactionAccessor>()
            .AddInsertMiddleware<LeveeEnqueue>(ServiceLifetime.Scoped);
    }

    /// <summary>
    /// Oxbow's data source, made as its worker is, which is before any of the Host's start checks: an unset connection string
    /// is refused here, naming the setting, rather than as the argument Npgsql's builder found missing.
    /// </summary>
    private static NpgsqlDataSource Connected(Func<IServiceProvider, NpgsqlDataSource>? jobs, IServiceProvider services)
    {
        try
        {
            return jobs is null ? services.GetRequiredService<NpgsqlDataSource>() : jobs(services);
        }
        catch (ArgumentException refused)
        {
            throw new InvalidOperationException(jobs is null
                ? JobsRoleChecks.NoConnection.Format("the app's role's, which a process that works no queue enqueues on", refused.Message, "Postgres:Logins:app")
                : JobsRoleChecks.NoConnection.Format("the jobs role's", refused.Message, "Postgres:Logins:jobs"), refused);
        }
    }

    /// <summary>How often the keys of processes whose jobs have completed are removed.</summary>
    internal static readonly TimeSpan ProcessKeysSweep = TimeSpan.FromMinutes(10);

    /// <summary>
    /// The tables Oxbow's own migrations create, as configured: what it installs, read from its DDL rather than guessed by
    /// prefix; and what the app's role may do on them, checked on its connection before the first operation.
    /// </summary>
    private static OwnedRelations OxbowTables(OxbowOptions options, Func<IReadOnlyList<string>> discarding)
    {
        var names = OxbowSchema.GetMigrations(0, OxbowSchema.LatestVersion, options.Schema, options.TablePrefix)
            .SelectMany(m => CreatedTable().Matches(m.Sql).Select(t => t.Groups[1].Value.Contains('.', StringComparison.Ordinal)
                ? t.Groups[1].Value : $"{options.Schema}.{t.Groups[1].Value}"))
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        return new(names, async (connection, transaction, ct) =>
            [.. await JobsRoleChecks.AppAsync(connection, transaction, options, names, ct), .. await JobsRoleChecks.EndsAsync(connection, transaction, discarding(), ct)]);
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"create\s+(?:unlogged\s+)?table\s+(?:if\s+not\s+exists\s+)?([a-z0-9_.]+)", System.Text.RegularExpressions.RegexOptions.IgnoreCase)]
    private static partial System.Text.RegularExpressions.Regex CreatedTable();

    /// <summary>
    /// <see cref="IJobs"/>: an operation enqueued as a job, authorized as its caller, run later through the pipeline for them.
    /// With <paramref name="sealSecrets"/>, an operation with <see cref="SecretAttribute"/> inputs may be enqueued too, its
    /// whole input encrypted at rest by Oxbow's args encryption (<c>AddArgsEncryption</c>, Oxbow.DataProtection), which the app
    /// registers with a key ring every node shares and a <c>UniqueKeySecret</c> (a unique job's key is a keyed hash of its
    /// sealed input; every process is sealed then, so a process started <c>Unique</c> is keyed by it), both checked as the Host starts.
    /// Without it, such an operation is refused.
    /// </summary>
    public static IOxbowBuilder AddLeveeJobs(this IOxbowBuilder oxbow, bool sealSecrets = false)
    {
        ArgumentNullException.ThrowIfNull(oxbow);
        oxbow.AddWorker<OperationJob, OperationJobWorker>();
        oxbow.AddWorker<ParentOperationJob, ParentOperationJobWorker>();
        oxbow.AddWorker<ProcessJob, ProcessJobWorker>();
        oxbow.AddWorker<SweepProcessKeys, SweepProcessKeysWorker>();
        oxbow.AddWorker<SettleJobEnds, SettleJobEndsWorker>();
        oxbow.AddDiscardHandler<JobEndHook>();
        // A module's jobs, its workers among them, registered with Levee's own, whichever of this and the composition comes first.
        ModuleRendezvous.When(oxbow.Services, composed =>
        {
            foreach (var module in composed.All.OfType<IJobsModule>())
            {
                module.Jobs(oxbow);
            }
        });
        var services = oxbow.Services;
        oxbow.Services.AddSingleton(sp => JobTable.Of(sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<OxbowOptions>>().Value));
        // A process's step's keys go once its job has completed, which Oxbow writes after the run returns: a sweep run by a
        // process that works a queue, never the run's own.
        JobsUpkeep.OnQueue(oxbow.Services, (o, upkeep) =>
        {
            o.AddPeriodicJob("levee_process_keys", PeriodicSchedule.Every(ProcessKeysSweep), () => new SweepProcessKeys(),
                new InsertOptions { Queue = upkeep });
            o.AddPeriodicJob("levee_job_ends", PeriodicSchedule.Every(JobEndings.Settling), () => new SettleJobEnds(),
                new InsertOptions { Queue = upkeep });
        });
        // Read at first use, once the composition has registered every process.
        oxbow.Services.AddSingleton(_ => new ProcessInputs(services));
        if (sealSecrets)
        {
            oxbow.AddWorker<SealedOperationJob, SealedOperationJobWorker>();
            oxbow.AddWorker<SealedProcessJob, SealedProcessJobWorker>();
            StartChecks.Add(oxbow.Services, SealedAtStart.Instance);
        }
        oxbow.Services.AddSingleton(new LeveeJobsOptions(sealSecrets));
        oxbow.Services.AddSingleton<JobEndings>();
        oxbow.Services.AddSingleton(sp => new JobEndsUsed(sp.GetRequiredService<OperationCatalog>(), sp.GetRequiredService<ProcessInputs>().Inputs));
        StartChecks.Add(oxbow.Services, new ProcessDiscardsAtStart());
        oxbow.Services.AddScoped<OxbowJobs>();
        oxbow.Services.AddScoped<IJobs>(provider => provider.GetRequiredService<OxbowJobs>());
        oxbow.Services.AddScoped<IPlatformJobs>(provider => provider.GetRequiredService<OxbowJobs>());
        oxbow.Services.AddScoped<JobsAdmin>();
        return oxbow;
    }
}

/// <summary>
/// The unit of work's transaction, for Oxbow's inserts, to its running handler alone: what's inserted through
/// <c>IOxbowClient</c> joins the operation's transaction as an <see cref="IJobs"/> enqueue does, held to the same bound, so
/// a check reaching the client by a path the build can't see (a hand-registered dependency) can't enqueue with its write.
/// </summary>
internal sealed class LeveeTransactionAccessor(IAmbientTransaction ambient, CurrentOperation current) : IOxbowTransactionAccessor
{
    public (NpgsqlConnection Connection, NpgsqlTransaction Transaction)? Current
    {
        get
        {
            if (ambient.Current is not ({ } connection, { } transaction))
            {
                return null;
            }
            var context = OxbowJobs.Running(current, "A job is inserted");
            if (OxbowJobs.WritableUndeclared(context))
            {
                throw new InvalidOperationException(JobChecks.InsertedWithoutWrite.Format(context.Descriptor.Name));
            }
            return (connection as NpgsqlConnection ?? throw new InvalidOperationException("Oxbow needs the unit of work on Npgsql."),
                transaction as NpgsqlTransaction ?? throw new InvalidOperationException("Oxbow needs the unit of work on Npgsql."));
        }
    }
}

internal sealed record LeveeJobsOptions(bool SealSecrets);

/// <summary>
/// Every Levee job is one Oxbow kind: the operation's name, its input as the wire carries it, who it runs for, and the trace
/// that enqueued it, as W3C's traceparent. The trace is infrastructure, so it's beside the input and never in it, and no
/// part of the unique key: the same work enqueued from two requests is one job, keyed as one queued without a trace is.
/// </summary>
/// <remarks>
/// Its deadline, its end and its timeout are what it's held to, not what it is: none is part of the unique key, so an equal job
/// still to run keeps its own. A job enqueued before one was kept has none. The binding of the delivery that enqueued it is
/// part of what it is: equal work enqueued by no delivery may reach what the delivery's can't, so it's never answered as one.
/// </remarks>
[JobKind("levee_operation")]
internal sealed record OperationJob([property: UniqueKey] string Operation, [property: UniqueKey] JsonElement Input, [property: UniqueKey] string Subject,
    [property: UniqueKey] bool System, [property: UniqueKey] string? Scope = null, string? TraceParent = null, CredentialKind? Credential = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DateTimeOffset? Deadline = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] JobEnding? Ending = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] TimeSpan? Timeout = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] SubjectKind? Kind = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? Member = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string[]? Access = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? Guest = null,
    [property: UniqueKey, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DeliveryBound? Bound = null,
    [property: UniqueKey, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Holder = null) : IJobArgs
{
    public OperationEnvelope Read() => new(Operation, Input, Subject, System, Scope, TraceParent, Credential, Deadline, Ending, Kind, Member == true, Access, Guest == true, Bound, Holder);
}

/// <summary>The same, for an operation with secret inputs: encrypted at rest, decrypted only to run.</summary>
[JobKind("levee_operation_sealed"), EncryptArgs]
internal sealed record SealedOperationJob([property: UniqueKey] string Operation, [property: UniqueKey] JsonElement Input,
    [property: UniqueKey] string Subject, [property: UniqueKey] bool System, [property: UniqueKey] string? Scope = null, string? TraceParent = null,
    CredentialKind? Credential = null, [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DateTimeOffset? Deadline = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] JobEnding? Ending = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] TimeSpan? Timeout = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] SubjectKind? Kind = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? Member = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string[]? Access = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? Guest = null,
    [property: UniqueKey, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DeliveryBound? Bound = null,
    [property: UniqueKey, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Holder = null)
    : IJobArgs
{
    public OperationEnvelope Read() => new(Operation, Input, Subject, System, Scope, TraceParent, Credential, Deadline, Ending, Kind, Member == true, Access, Guest == true, Bound, Holder);
}

/// <summary>
/// An operation's job a client a member consented to at a parent enqueued: a kind of its own, which a worker of a release
/// before it has no worker for and never runs, so nothing runs it unheld to that parent. Its parent and client are what it is,
/// so equal work the member's own session enqueued is never answered as it. Never sealed: an operation with secret inputs isn't
/// enqueued through such a client.
/// </summary>
[JobKind(OxbowSql.ParentKind)]
internal sealed record ParentOperationJob([property: UniqueKey] string Operation, [property: UniqueKey] JsonElement Input, [property: UniqueKey] string Subject,
    [property: UniqueKey] bool System, [property: UniqueKey] string Parent, [property: UniqueKey] string Client, string? TraceParent = null,
    CredentialKind? Credential = null, [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DateTimeOffset? Deadline = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] TimeSpan? Timeout = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] SubjectKind? Kind = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string[]? Access = null) : IJobArgs
{
    // Its caller is a member, limited to the words they consented to, held to no scope key: the input names the partition.
    public OperationEnvelope Read() => new(Operation, Input, Subject, System, Scope: null, TraceParent, Credential, Deadline, Ending: null, Kind, Member: true, Access,
        Parent: Parent, Client: Client);
}

/// <summary>Whether a job's or a process's caller was a member: kept with it so it's restored as one.</summary>
internal static class Members
{
    public static bool? Of(Principal caller) => caller is IMemberPrincipal ? true : null;

    /// <summary>Whether it was a guest's: kept, so its run is held to the guest's own partition.</summary>
    public static bool? Guest(Principal caller) => Guests.Confined(caller) ? true : null;
}

/// <summary>An operation's job as either kind carries it, sealed or not.</summary>
internal sealed record OperationEnvelope(string Operation, JsonElement Input, string Subject, bool System, string? Scope, string? TraceParent,
    CredentialKind? Credential, DateTimeOffset? Deadline, JobEnding? Ending, SubjectKind? Kind = null, bool Member = false, string[]? Access = null, bool Guest = false,
    DeliveryBound? Bound = null, string? Holder = null, string? Parent = null, string? Client = null)
{
    public JobEndCaller Caller => new(Subject, System, Scope, Credential, Kind, Member, Access, Guest, Bound, Holder);
}

/// <summary>
/// What a job whose operation declares a discard was enqueued with: the discard, the app's attempts (Oxbow's are a few more,
/// for crashes), and the scope it was authorized in, which its discard runs in too.
/// </summary>
internal sealed record JobEnding(string Discard, int Attempts, string? Target, bool TargetUnscoped,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? TargetHolder = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? TargetEveryHolder = null)
{
    public WorkScope Scope => new(Target, ReadOnly: false) { Unscoped = TargetUnscoped, Holder = TargetHolder, EveryHolder = TargetEveryHolder == true };
}

/// <summary>A process: its input's type by name and assembly, its input, who it runs for, where, and the trace that started it.</summary>
[JobKind("levee_process")]
internal sealed record ProcessJob([property: UniqueKey] string Process, [property: UniqueKey] JsonElement Input, [property: UniqueKey] string Subject,
    [property: UniqueKey] bool System, [property: UniqueKey] string? Scope = null, [property: UniqueKey] bool Unscoped = false, string? TraceParent = null,
    CredentialKind? Credential = null, [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] TimeSpan? Timeout = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] SubjectKind? Kind = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? Member = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string[]? Access = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? Guest = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] JobEnding? Ending = null,
    [property: UniqueKey, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DeliveryBound? Bound = null,
    [property: UniqueKey, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Holder = null)
    : IJobArgs;

[JobKind("levee_process_sealed"), EncryptArgs]
internal sealed record SealedProcessJob([property: UniqueKey] string Process, [property: UniqueKey] JsonElement Input, [property: UniqueKey] string Subject,
    [property: UniqueKey] bool System, [property: UniqueKey] string? Scope = null, [property: UniqueKey] bool Unscoped = false, string? TraceParent = null,
    CredentialKind? Credential = null, [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] TimeSpan? Timeout = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] SubjectKind? Kind = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? Member = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string[]? Access = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? Guest = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] JobEnding? Ending = null,
    [property: UniqueKey, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DeliveryBound? Bound = null,
    [property: UniqueKey, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Holder = null)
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
    IServiceProvider services, Microsoft.Extensions.Options.IOptions<OxbowOptions> oxbow, JobTable table) : IJobs, IPlatformJobs
{
    public async Task<Enqueued> StartAsync<TInput>(TInput input, JobOptions? options, CancellationToken ct)
        where TInput : notnull
    {
        ArgumentNullException.ThrowIfNull(input);
        if (AmbientOperation.Filtering is { } filtering)
        {
            throw filtering.Refuse(JobChecks.FromFilter.Format(filtering.Source, $"starts the process {typeof(TInput).Name}"));
        }
        var context = Running(current, "A process is started");
        // Refused as the caller's before what it starts is looked at: the call answers it, its write rolled back, whatever its
        // handler makes of this or of any later mistake it catches. The same write starts it from the staff's own session.
        if (Dispatcher.StaffConnected(context.Descriptor.Name, $"starts the process {typeof(TInput).Name}", context.Principal, context) is { } connected)
        {
            throw new OperationFailedException(connected);
        }
        if (options?.Deadline is not null)
        {
            throw new InvalidOperationException(JobChecks.ProcessDeadline.Format(typeof(TInput).Name));
        }
        CheckTimeout(typeof(TInput).Name, options);
        if (services.GetService(typeof(IServiceProviderIsService)) is IServiceProviderIsService known && !known.IsService(typeof(IProcess<TInput>)))
        {
            throw new InvalidOperationException(JobChecks.NoProcess.Format(typeof(TInput).Name));
        }
        if (!context.DeclaresWrite)
        {
            throw new InvalidOperationException(JobChecks.StartedFromRead.Format(context.Descriptor.Name));
        }
        if (context.Principal is IParentScopedPrincipal)
        {
            throw new InvalidOperationException(JobChecks.StartedByParent.Format(context.Descriptor.Name, context.Principal.GetType().Name));
        }
        if (ParentBound.Of(context.Principal) is not null)
        {
            throw new OperationFailedException(context.Refuse(Error.Forbidden(LeveeErrors.ParentElsewhere,
                JobChecks.StartedByParentDelegate.Format(context.Descriptor.Name, context.Principal.GetType().Name))));
        }
        if (Dispatcher.IsHanded(context.Principal))
        {
            throw new InvalidOperationException(JobChecks.StartedByHandedDelivery.Format(context.Descriptor.Name));
        }
        if (context.Scope.Parent is not null)
        {
            throw new InvalidOperationException(MembershipChecks.AtParentWrite.Format(context.Descriptor.Name, $"starts the process {typeof(TInput).Name}",
                "start it from a partition's write, or from the caller once this write has committed"));
        }
        // Stored and read back on every run: held to the contract language, as a step's result is, so what's read is what was stored.
        if (OperationCatalog.Unreadable(typeof(TInput)) is { } unreadable)
        {
            throw new InvalidOperationException($"{typeof(TInput).Name} can't start a process: it isn't one the job can store and read back: {unreadable}");
        }
        // Taken once, written and read back: what's judged for secrets is what's stored, a sequence read once included.
        var stored = JsonSerializer.SerializeToElement(input, LeveeJson.Options);
        // Held as the catalog publishes it: its type's own arguments are lost at run time, its members' places aren't.
        if (ContractNulls.Find(stored, typeof(TInput), ContractNulls.Of(typeof(TInput), takesNull: false)) is { } at)
        {
            throw new InvalidOperationException($"{typeof(TInput).Name} can't start a process: it holds null at {at}, which its type doesn't take there.");
        }
        var secret = LeveeJson.FindSecretIn(stored.Deserialize<TInput>(LeveeJson.Options)!, typeof(TInput), LeveeJson.Options);
        if (secret is not null && !jobs.SealSecrets)
        {
            throw new InvalidOperationException(JobChecks.SecretProcessInput.Format(typeof(TInput).Name, secret));
        }
        var (subject, system) = context.Principal switch
        {
            JobPrincipal job => (job.Subject, job.System),
            SystemPrincipal platform => (platform.Subject, true),
            _ => (context.Principal.Subject, false),
        };
        // A process is held to its start's scope and holder, step by step: one reaching every holder's rows has no holder to hold it to.
        if (context.Scope.EveryHolder)
        {
            throw new InvalidOperationException(JobChecks.ProcessFromEveryHolder.Format(typeof(TInput).Name, context.Descriptor.Name));
        }
        if (context.Scope.Consenting)
        {
            throw new InvalidOperationException(HolderConsentChecks.ConsentingUses.Format(context.Descriptor.Name, context.Scope.Holder, $"start the process {typeof(TInput).Name}"));
        }
        // The scope the starting operation was authorized in: every step runs there, as a caller-scoped job does.
        var scope = context.Scope.Key;
        var unscoped = context.Scope.Unscoped;
        var name = ProcessInputs.NameOf(typeof(TInput));
        var ending = Ending(typeof(TInput).Name, typeof(TInput), options, context.Scope);
        var insert = new InsertOptions
        {
            ScheduledAt = options?.RunAt,
            Queue = options?.Queue,
            // A crash ends an attempt Levee didn't decide: the margin lets the next run decide the end, past the app's attempts.
            MaxAttempts = ending is null ? options?.MaxAttempts : ending.Attempts + JobEndings.Margin,
            Unique = options is { Unique: true } ? new UniqueOptions { ByArgs = true, ByState = LiveStates } : null,
            Metadata = Traced(Named(JobTarget.Of(context.Scope), name, ending), out var traced),
        };
        // Sealed whenever jobs seal: its steps' results are sealed with its input, and any step may answer a secret.
        var trace = EnqueuedBy.Current();
        var inserting = traced is null ? 0 : DevCapture.Mark();
        var result = secret is null && !jobs.SealSecrets
            ? await client.InsertAsync(new ProcessJob(name, stored, subject, system, scope, unscoped, trace, Dispatcher.CredentialOf(context.Principal), options?.Timeout,
                Dispatcher.KeptKind(context.Principal, system), Members.Of(context.Principal), CredentialLimits.Stored(context.Principal), Members.Guest(context.Principal), ending,
                DeliveryBound.Of(context.Principal), context.Scope.Holder), insert, ct)
            : await client.InsertAsync(new SealedProcessJob(name, stored, subject, system, scope, unscoped, trace, Dispatcher.CredentialOf(context.Principal),
                options?.Timeout, Dispatcher.KeptKind(context.Principal, system), Members.Of(context.Principal), CredentialLimits.Stored(context.Principal), Members.Guest(context.Principal),
                ending, DeliveryBound.Of(context.Principal), context.Scope.Holder), insert, ct);
        Enqueued(traced, inserting, "process", type: typeof(TInput).Name, result.UniqueSkippedAsDuplicate);
        return new Enqueued(result.Job.Id, result.UniqueSkippedAsDuplicate);
    }

    /// <summary>What staff are shown of a job its envelope may hide (sealed): what it runs, and the attempts its discard is decided after.</summary>
    private static System.Text.Json.Nodes.JsonObject Named(System.Text.Json.Nodes.JsonObject metadata, string name, JobEnding? ending)
    {
        metadata[OxbowSql.JobName] = name;
        if (ending is not null)
        {
            metadata[OxbowSql.EndingAttempts] = ending.Attempts;
        }
        return metadata;
    }

    /// <summary>
    /// A job's metadata, naming the call that enqueues it where one is captured (<see cref="OxbowSql.Call"/>): what each of its
    /// attempts is linked to. A duplicate skipped keeps its first enqueuer's.
    /// </summary>
    private static System.Text.Json.Nodes.JsonObject Traced(System.Text.Json.Nodes.JsonObject metadata, out DevCapture? traced)
    {
        traced = DevCapture.Current;
        if (traced is not null)
        {
            metadata[OxbowSql.Call] = traced.CallId;
        }
        return metadata;
    }

    private static void Enqueued(DevCapture? traced, long since, string kind, string type, bool duplicate)
    {
        if (traced is null)
        {
            return;
        }
        traced.Step(DevStepName.Enqueue, since, duplicate ? $"{type}: a live job already, kept as it was" : type);
        if (!duplicate)
        {
            traced.Enqueued(kind, type);
        }
    }

    /// <summary>
    /// The operation whose handler is running in this scope, in its transaction: only a handler acts. An access policy or an
    /// admission decides, and one of its tasks left running after it ended (or the handler's) acts for no call.
    /// </summary>
    internal static OperationContext Running(CurrentOperation current, string what) =>
        AmbientOperation.Current is OperationContext running && ReferenceEquals(running, current.Context)
            ? running
            : throw new InvalidOperationException(JobChecks.NotFromHandler.Format(what, current.Context is { } context
                ? $"{context.Descriptor.Name}'s handler isn't what's running (an access policy or an admission decides, and doesn't act; a task left running after it ended acts for no call)"
                : "there's no operation in this scope"));

    /// <summary>
    /// A writable transaction whose operation declares no write (External alone): its insert would commit. A read's is refused by
    /// its read-only transaction, answered as the undeclared write it is.
    /// </summary>
    internal static bool WritableUndeclared(OperationContext context) => !context.Scope.ReadOnly && !context.DeclaresWrite;

    private static void CheckTimeout(string what, JobOptions? options)
    {
        if (options?.Timeout is { } timeout && !JobOptions.Takes(timeout))
        {
            throw new InvalidOperationException(JobChecks.Timeout.Format(what, timeout));
        }
    }

    /// <summary>A finished job doesn't block an equal new one: only one still to run does.</summary>
    private static readonly IReadOnlyList<JobState> LiveStates =
        [JobState.Available, JobState.Pending, JobState.Running, JobState.Scheduled, JobState.Retryable];

    public Task<Result<Enqueued>> EnqueueAsync(IOperation operation, JobOptions? options, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(operation);
        UnfilteredEnqueue(operation);
        var context = Running(current, "A job is enqueued");
        // Refused as the caller's before what it enqueues is looked at, as a process's start is. A job of the platform's, sent as
        // its declared sender (EnqueueAsAsync), isn't the connection's to hold.
        if (Dispatcher.StaffConnected(dispatcher.Catalog.Find(operation.GetType())?.Name ?? operation.GetType().Name, "is enqueued", context.Principal, context) is { } connected)
        {
            return Task.FromResult<Result<Enqueued>>(connected);
        }
        return EnqueueAsync(context, context.Principal, operation, options, ct);
    }

    public async Task<Result<Enqueued>> EnqueueAsAsync(SystemPrincipal caller, IOperation operation, JobOptions? options, CancellationToken ct)
    {
        // Held by whoever enqueues it, not only by whom it runs as: the platform's job from a handed delivery runs nowhere it's held.
        ArgumentNullException.ThrowIfNull(operation);
        UnfilteredEnqueue(operation);
        var context = Running(current, "A job is enqueued");
        if (Dispatcher.HandedOff(dispatcher.Catalog.Find(operation.GetType())?.Name ?? operation.GetType().Name, context.Principal) is { } handed)
        {
            return handed;
        }
        var platform = services.GetService(typeof(PlatformEnqueue)) as PlatformEnqueue;
        if (platform is null || services.GetService(typeof(IAmbientTransaction)) is not IAmbientTransaction { Current: not null })
        {
            throw new InvalidOperationException(JobChecks.NotFromHandler.Format("A job of the platform's is enqueued", "there's no operation's transaction to enqueue it in"));
        }
        platform.As = caller;
        try
        {
            return await EnqueueAsync(context, caller, operation, options, ct);
        }
        finally
        {
            platform.As = null;
        }
    }

    /// <summary>Refused first, before what runs is looked for: a refusal of a filter's, caught where it's thrown, still fails it.</summary>
    private void UnfilteredEnqueue(IOperation operation)
    {
        if (AmbientOperation.Filtering is { } filtering)
        {
            throw filtering.Refuse(JobChecks.FromFilter.Format(filtering.Source, $"enqueues {dispatcher.Catalog.Find(operation.GetType())?.Name ?? operation.GetType().Name}"));
        }
    }

    private async Task<Result<Enqueued>> EnqueueAsync(OperationContext enqueuing, Principal caller, IOperation operation, JobOptions? options, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(operation);
        var descriptor = dispatcher.Catalog.Find(operation.GetType())
            ?? throw new ArgumentException($"{operation.GetType().Name} isn't in the catalog.", nameof(operation));
        if (enqueuing.Scope.Consenting)
        {
            throw new InvalidOperationException(HolderConsentChecks.ConsentingUses.Format(enqueuing.Descriptor.Name, enqueuing.Scope.Holder, $"enqueue {descriptor.Name}"));
        }
        // A holder's consent is the signed-in person's, from their browser: never a job's, whoever enqueues it.
        if (descriptor.Holders == Holders.Consent)
        {
            throw new InvalidOperationException(HolderConsentChecks.ConsentSent.Format(enqueuing.Descriptor.Name, descriptor.Name));
        }
        if (Queued.Refusal(descriptor.Name, descriptor.Idempotency, descriptor.Streams) is not null)
        {
            throw new InvalidOperationException(descriptor.Streams ? JobChecks.Streams.Format(descriptor.Name) : JobChecks.NotRepeatable.Format(descriptor.Name));
        }
        CheckTimeout(descriptor.Name, options);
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
            throw new InvalidOperationException(JobChecks.SecretInput.Format(descriptor.Name, secret));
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
        var ending = Ending(descriptor, options, authorized.Value);
        var parent = ParentBound.Of(caller);
        // A discard runs later from its end's record, and a sealed job is another kind, neither keeping a parent: nothing would
        // hold either to the consent's.
        if (parent is not null && (ending is not null || secret is not null))
        {
            return Error.Forbidden(LeveeErrors.ParentElsewhere, ending is not null
                ? JobChecks.DiscardUnderParent.Format(descriptor.Name, ending.Discard)
                : JobChecks.SecretUnderParent.Format(descriptor.Name, secret));
        }
        if (WritableUndeclared(enqueuing))
        {
            throw new InvalidOperationException(JobChecks.EnqueuedWithoutWrite.Format(enqueuing.Descriptor.Name, descriptor.Name));
        }
        var insert = new InsertOptions
        {
            ScheduledAt = options?.RunAt,
            Queue = options?.Queue,
            // A crash ends an attempt Levee didn't decide: the margin lets the next run decide the end, past the app's attempts.
            MaxAttempts = ending is null ? options?.MaxAttempts : ending.Attempts + JobEndings.Margin,
            Unique = options is { Unique: true } ? new UniqueOptions { ByArgs = true, ByState = LiveStates } : null,
            // Where it was authorized, which for an operation scoped by its input (or the platform's, enqueued from a tenant's
            // write) isn't the scope of whoever enqueued it.
            Metadata = Traced(Named(JobTarget.Of(authorized.Value), descriptor.Name, ending), out var traced),
        };
        var trace = EnqueuedBy.Current();
        var inserting = traced is null ? 0 : DevCapture.Mark();
        var result = parent is not null
            ? await client.InsertAsync(new ParentOperationJob(descriptor.Name, input, subject, system, parent, StaffDelegation.ClientOf(caller) ?? "", trace,
                Dispatcher.CredentialOf(caller), options?.Deadline, options?.Timeout, Dispatcher.KeptKind(caller, system), CredentialLimits.Stored(caller)), insert, ct)
            : secret is null
            ? await client.InsertAsync(new OperationJob(descriptor.Name, input, subject, system, scope, trace, Dispatcher.CredentialOf(caller), options?.Deadline, ending,
                options?.Timeout, Dispatcher.KeptKind(caller, system), Members.Of(caller), CredentialLimits.Stored(caller), Members.Guest(caller), DeliveryBound.Of(caller),
                Dispatcher.HeldBy(caller)), insert, ct)
            : await client.InsertAsync(new SealedOperationJob(descriptor.Name, input, subject, system, scope, trace, Dispatcher.CredentialOf(caller), options?.Deadline,
                ending, options?.Timeout, Dispatcher.KeptKind(caller, system), Members.Of(caller), CredentialLimits.Stored(caller), Members.Guest(caller),
                DeliveryBound.Of(caller), Dispatcher.HeldBy(caller)), insert, ct);
        Enqueued(traced, inserting, "job", descriptor.Name, result.UniqueSkippedAsDuplicate);
        return new Enqueued(result.Job.Id, result.UniqueSkippedAsDuplicate);
    }

    public async Task<JobCancelled> CancelAsync(long jobId, CancellationToken ct)
    {
        var context = Running(current, "A job is cancelled");
        // Committed with a write, or not at all: an operation that declares none has nothing to commit it with.
        if (!context.DeclaresWrite)
        {
            throw new InvalidOperationException(JobChecks.CancelledWithoutWrite.Format(context.Descriptor.Name, jobId));
        }
        if (context.Scope.Parent is not null)
        {
            throw new InvalidOperationException(MembershipChecks.AtParentWrite.Format(context.Descriptor.Name, $"cancels job {jobId}",
                "cancel it from the write of the partition it was enqueued in, or from the platform's"));
        }
        if (services.GetService(typeof(IAmbientTransaction)) is not IAmbientTransaction { Current: ({ } connection, { } transaction) })
        {
            throw new InvalidOperationException(JobChecks.NotFromHandler.Format("A job is cancelled", "there's no operation's transaction to cancel it in"));
        }
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"select {table.Cancel}(@job)";
        command.Parameters.Add(new NpgsqlParameter<long>("job", jobId));
        object? cancelled;
        try
        {
            cancelled = await command.ExecuteScalarAsync(ct);
        }
        catch (PostgresException e) when (e.SqlState is PostgresErrorCodes.UndefinedFunction or PostgresErrorCodes.InsufficientPrivilege)
        {
            throw new InvalidOperationException(JobChecks.CancelUngranted.Format(context.Descriptor.Name, jobId, table.Cancel), e);
        }
        return cancelled switch
        {
            "waiting" => JobCancelled.Waiting,
            "running" => JobCancelled.Running,
            _ => JobCancelled.None,
        };
    }

    /// <summary>
    /// The end a job of <paramref name="descriptor"/>'s is held to, kept with it as it's enqueued: its discard, and the app's
    /// attempts, in the scope it's authorized in. Its discard's input is kept until it's sent, so one carrying a secret is
    /// refused unless jobs seal.
    /// </summary>
    private JobEnding? Ending(OperationDescriptor descriptor, JobOptions? options, WorkScope authorized) =>
        Ending(descriptor.Name, descriptor.InputType, options, authorized);

    /// <param name="input">A job's operation's input, or a process's: whichever declares the discard.</param>
    private JobEnding? Ending(string name, Type input, JobOptions? options, WorkScope authorized)
    {
        if (JobDiscards.Of(input) is not [var discard] || dispatcher.Catalog.Find(discard) is not { } discards)
        {
            return null;
        }
        if (!jobs.SealSecrets && LeveeJson.FindSecret(discard, LeveeJson.Options) is { } secret)
        {
            throw new InvalidOperationException(JobEndChecks.DiscardSecretUnsealed.Format(name, discards.Name, secret));
        }
        return new JobEnding(discards.Name, options?.MaxAttempts ?? oxbow.Value.MaxAttempts, authorized.Key, authorized.Unscoped, authorized.Holder, authorized.EveryHolder ? true : null);
    }
}

/// <summary>
/// Runs the job's operation through the dispatcher, in a unit of work of its own, as a <see cref="JobPrincipal"/> for whoever
/// enqueued it. A refusal is final (the job is cancelled with it); a transient failure (<see cref="Error.Transient"/>: the
/// store or a vendor unavailable, or a bug) is retried by Oxbow, with its backoff or after the error's own
/// <see cref="Error.RetryAfter"/>, until its attempts run out. A worker holds nothing scoped, so nothing Oxbow disposes after
/// it returns can change what it told Oxbow: what a run needs is in a scope of the run's own.
/// </summary>
internal sealed class OperationJobWorker(IServiceScopeFactory scopes, Dispatcher dispatcher, JobEndings endings, TimeProvider time, ILogger<OperationJobWorker> log,
    JobTable table, [FromKeyedServices(LeveeOxbow.JobsDataSource)] NpgsqlDataSource jobs)
    : IWorker<OperationJob>
{
    public Task WorkAsync(Job<OperationJob> job, CancellationToken cancellationToken) =>
        Run.TracedAsync(dispatcher, jobs, job.Metadata, job.Id, job.Attempt, job.Args.Operation, process: false, job.Args.Scope, (dev, traced) =>
            Run.UnlessCancelledAsync(() => Run.OperationAsync(scopes, dispatcher, endings, time, log, JobAttempt.Of(job), job.Args.Read(), cancellationToken, dev, traced),
                jobs, table, job.Id, log, cancellationToken, dev), cancellationToken);

    public TimeSpan? GetTimeout(Job<OperationJob> job) => StoredTimeout.Read(job.Id, job.Args.Timeout, log);
}

internal sealed class ParentOperationJobWorker(IServiceScopeFactory scopes, Dispatcher dispatcher, JobEndings endings, TimeProvider time, ILogger<ParentOperationJobWorker> log,
    JobTable table, [FromKeyedServices(LeveeOxbow.JobsDataSource)] NpgsqlDataSource jobs)
    : IWorker<ParentOperationJob>
{
    // Whole or not at all, whatever its row lacks: never read as an ordinary member's job.
    public Task WorkAsync(Job<ParentOperationJob> job, CancellationToken cancellationToken) =>
        string.IsNullOrWhiteSpace(job.Args.Parent) || string.IsNullOrWhiteSpace(job.Args.Client) || job.Args.Access is null
            ? Task.FromException(new JobCancelException(JobChecks.ParentIncomplete.Format(job.Id)))
            : Run.TracedAsync(dispatcher, jobs, job.Metadata, job.Id, job.Attempt, job.Args.Operation, process: false, scope: null, (dev, traced) =>
            Run.UnlessCancelledAsync(() => Run.OperationAsync(scopes, dispatcher, endings, time, log, JobAttempt.Of(job), job.Args.Read(), cancellationToken, dev, traced),
                jobs, table, job.Id, log, cancellationToken, dev), cancellationToken);

    public TimeSpan? GetTimeout(Job<ParentOperationJob> job) => StoredTimeout.Read(job.Id, job.Args.Timeout, log);
}

internal sealed class SealedOperationJobWorker(IServiceScopeFactory scopes, Dispatcher dispatcher, JobEndings endings, TimeProvider time,
    ILogger<SealedOperationJobWorker> log, JobTable table, [FromKeyedServices(LeveeOxbow.JobsDataSource)] NpgsqlDataSource jobs)
    : IWorker<SealedOperationJob>
{
    public Task WorkAsync(Job<SealedOperationJob> job, CancellationToken cancellationToken) =>
        Run.TracedAsync(dispatcher, jobs, job.Metadata, job.Id, job.Attempt, job.Args.Operation, process: false, job.Args.Scope, (dev, traced) =>
            Run.UnlessCancelledAsync(() => Run.OperationAsync(scopes, dispatcher, endings, time, log, JobAttempt.Of(job), job.Args.Read(), cancellationToken, dev, traced),
                jobs, table, job.Id, log, cancellationToken, dev), cancellationToken);

    public TimeSpan? GetTimeout(Job<SealedOperationJob> job) => StoredTimeout.Read(job.Id, job.Args.Timeout, log);
}

/// <summary>
/// A module's queues each of whose workers one of its jobs takes for a long term (a held socket's holder), each with a queue some
/// process works wherever that one is: Levee's upkeep is never enqueued on the first, and falls back to the second.
/// </summary>
internal interface IHeldQueues
{
    IEnumerable<(string Held, string Worked)> Queues { get; }
}

/// <summary>The queue Levee's own upkeep (and a module's) is enqueued on, where the process works one.</summary>
internal static class JobsUpkeep
{
    /// <summary>
    /// The first queue worked, by name, so some process works it; never a held queue, each of whose workers a job takes for its
    /// term. A process that works only held queues still has one, since Oxbow's leader enqueues what it registers: the first, by
    /// name, of the queues worked wherever they are, which some process works. Null where it works none.
    /// </summary>
    public static string? Queue(OxbowOptions options, IEnumerable<IHeldQueues> modules)
    {
        if (options.Queues.Count == 0)
        {
            return null;
        }
        var held = modules.SelectMany(m => m.Queues).ToList();
        var holding = held.Select(h => h.Held).ToHashSet(StringComparer.Ordinal);
        return options.Queues.Keys.Where(q => !holding.Contains(q)).Order(StringComparer.Ordinal).FirstOrDefault()
            ?? held.Select(h => h.Worked).Order(StringComparer.Ordinal).FirstOrDefault();
    }

    /// <summary>
    /// <paramref name="add"/> with the upkeep's queue, as Oxbow's options are made where the process works one: read then, so a
    /// held queue a module learns of before or after is seen.
    /// </summary>
    public static void OnQueue(IServiceCollection services, Action<OxbowOptions, string> add) =>
        services.AddOptions<OxbowOptions>().PostConfigure<IEnumerable<IHeldQueues>>((o, held) =>
        {
            if (Queue(o, held) is { } upkeep)
            {
                add(o, upkeep);
            }
        });
}

/// <summary>
/// A run's timeout as its envelope stores it, as each worker hands it to Oxbow: one <see cref="JobOptions.Timeout"/> wouldn't
/// take (a row written by hand or by another writer, an infinite one) is none, so the run is held to the node's
/// <c>JobTimeout</c>. Oxbow asks at each attempt and as its rescuer passes, so each job is warned of once.
/// </summary>
internal static partial class StoredTimeout
{
    private const int Remembered = 1024;

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<long, byte> Warned = new();

    public static TimeSpan? Read(long job, TimeSpan? stored, ILogger log)
    {
        if (stored is not { } timeout || JobOptions.Takes(timeout))
        {
            return stored;
        }
        // Bounded: forgetting them all at once only warns of a job again.
        if (Warned.Count >= Remembered)
        {
            Warned.Clear();
        }
        if (Warned.TryAdd(job, 0))
        {
            LogIgnored(log, job, timeout);
        }
        return null;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Job {Job} stores a timeout of {Timeout}, which JobOptions.Timeout doesn't take (a millisecond up to "
        + "JobOptions.MaxTimeout): it's held to the node's JobTimeout instead")]
    private static partial void LogIgnored(ILogger logger, long job, TimeSpan timeout);
}

/// <summary>
/// An operation's job's attempt, as its worker reads it: which one, when it began (what its lock is held to), what the
/// attempts before it failed with, and where its outcome goes for operators (<c>levee_outcome</c>).
/// </summary>
internal sealed record JobAttempt(long Id, JsonElement Metadata, int Number, DateTimeOffset AttemptedAt, IReadOnlyList<AttemptError> Errors, Action<string> Outcome)
{
    public static JobAttempt Of<TArgs>(Job<TArgs> job)
        where TArgs : IJobArgs =>
        new(job.Id, job.Metadata, job.Attempt, job.Row.AttemptedAt ?? DateTimeOffset.MinValue, job.Errors,
            outcome => job.SetOutput(new Dictionary<string, string>(StringComparer.Ordinal) { ["levee_outcome"] = outcome }));
}

/// <summary>
/// Runs a process as the caller that started it, in its scope: each step it sends is an operation of its own. A snooze runs
/// it again later; an exception is a failed run, retried by Oxbow until its attempts run out. Like a job's worker, it holds
/// nothing scoped.
/// </summary>
internal sealed class ProcessJobWorker(IServiceScopeFactory scopes, Dispatcher dispatcher, ProcessInputs inputs, JobTable table, JobEndings endings,
    ILogger<ProcessJobWorker> log, [FromKeyedServices(LeveeOxbow.JobsDataSource)] NpgsqlDataSource jobs, Microsoft.Extensions.Options.IOptions<OxbowOptions> oxbow)
    : IWorker<ProcessJob>
{
    public Task WorkAsync(Job<ProcessJob> job, CancellationToken cancellationToken) =>
        Run.TracedAsync(dispatcher, jobs, job.Metadata, job.Id, job.Attempt, job.Args.Process, process: true, job.Args.Scope, (dev, traced) =>
            Run.UnlessCancelledAsync(() => Run.ProcessAsync(scopes, dispatcher, inputs, log, jobs, job.Id, job.Metadata, job.Args.Process, job.Args.Input, job.Args.Subject,
                job.Args.System, job.Args.Scope, job.Args.Unscoped, job.Args.Credential, job.Args.Kind, job.Args.Member == true, job.Args.Access, job.Args.Guest == true,
                job.Args.Bound, job.Args.Holder, job.Attempt,
                new Attempt(table.Name, table.Hold, job.Id, job.StepAsync, job.HeartbeatAsync, Attempt.HeartbeatEvery(oxbow.Value), job.Row.AttemptedAt!.Value, Seal: null),
                EnqueuedBy.Read(job.Args.TraceParent), new ProcessEnd(job.Args.Ending, endings, JobAttempt.Of(job)),
                cancellationToken, dev, traced), jobs, table, job.Id, log, cancellationToken, dev), cancellationToken);

    public TimeSpan? GetTimeout(Job<ProcessJob> job) => StoredTimeout.Read(job.Id, job.Args.Timeout, log);
}

internal sealed class SealedProcessJobWorker(IServiceScopeFactory scopes, Dispatcher dispatcher, ProcessInputs inputs, JobTable table, IJobArgsProtector protector,
    JobEndings endings, ILogger<SealedProcessJobWorker> log, [FromKeyedServices(LeveeOxbow.JobsDataSource)] NpgsqlDataSource jobs,
    Microsoft.Extensions.Options.IOptions<OxbowOptions> oxbow) : IWorker<SealedProcessJob>
{
    // Its own purpose, apart from the kind's args and its steps' results, so none is read as another.
    private const string Kept = "levee_process_sealed.kept";

    public Task WorkAsync(Job<SealedProcessJob> job, CancellationToken cancellationToken) =>
        Run.TracedAsync(dispatcher, jobs, job.Metadata, job.Id, job.Attempt, job.Args.Process, process: true, job.Args.Scope, (dev, traced) =>
            Run.UnlessCancelledAsync(() => Run.ProcessAsync(scopes, dispatcher, inputs, log, jobs, job.Id, job.Metadata, job.Args.Process, job.Args.Input, job.Args.Subject,
                job.Args.System, job.Args.Scope, job.Args.Unscoped, job.Args.Credential, job.Args.Kind, job.Args.Member == true, job.Args.Access, job.Args.Guest == true,
                job.Args.Bound, job.Args.Holder, job.Attempt,
                new Attempt(table.Name, table.Hold, job.Id, job.StepAsync, job.HeartbeatAsync, Attempt.HeartbeatEvery(oxbow.Value), job.Row.AttemptedAt!.Value,
                    new ResultSeal(r => protector.ProtectStepResult(Kept, r), p => protector.UnprotectStepResult(Kept, p), k => protector.HashUniqueKey(k))),
                EnqueuedBy.Read(job.Args.TraceParent), new ProcessEnd(job.Args.Ending, endings, JobAttempt.Of(job)), cancellationToken, dev, traced),
                jobs, table, job.Id, log, cancellationToken, dev), cancellationToken);

    public TimeSpan? GetTimeout(Job<SealedProcessJob> job) => StoredTimeout.Read(job.Id, job.Args.Timeout, log);
}

/// <summary>
/// A process's job attempt: its job and the table it's in, which name the process in its steps' keys; its steps, recorded by
/// Oxbow; which attempt a write is held to; and how what it keeps is sealed, null where its steps' results aren't.
/// </summary>
internal sealed record Attempt(
    string Jobs,
    string Hold,
    long Job,
    Func<string, Func<CancellationToken, Task<string>>, CancellationToken, Task<string>> Step,
    Func<CancellationToken, Task> Heartbeat,
    TimeSpan HeartbeatInterval,
    DateTimeOffset AttemptedAt,
    ResultSeal? Seal)
{
    /// <summary>
    /// How often a long step tells the queue its run is alive: as often as Oxbow writes a heartbeat (a tenth of its rescue
    /// horizon, at most every 30 seconds), never a delay a timer can't take.
    /// </summary>
    public static TimeSpan HeartbeatEvery(OxbowOptions options) =>
        TimeSpan.FromTicks(Math.Max(TimeSpan.TicksPerMillisecond, Math.Min(TimeSpan.FromSeconds(30).Ticks, options.RescueStuckJobsAfter.Ticks / 10)));
}

/// <summary>What a process's run needs of its end: the one it was started with, if its input declared a discard, and the attempt it's decided by.</summary>
internal sealed record ProcessEnd(JobEnding? Ending, JobEndings Endings, JobAttempt Attempt);

/// <summary>The table this configuration's jobs are in, schema-qualified: job ids are each table's own.</summary>
internal sealed record JobTable(string Name, string Hold, string Cancel)
{
    public static JobTable Of(OxbowOptions options) =>
        new($"{options.Schema}.{options.TablePrefix}job", $"public.levee_{options.TablePrefix}hold_attempt", $"public.levee_{options.TablePrefix}cancel_job");
}

/// <summary>Removes, every so often, the keys processes kept for their steps' writes once their jobs have completed or are gone.</summary>
[JobKind("levee_process_keys")]
internal sealed record SweepProcessKeys : IJobArgs;

internal sealed class SweepProcessKeysWorker(Dispatcher dispatcher, JobTable jobs) : IWorker<SweepProcessKeys>
{
    public Task WorkAsync(Job<SweepProcessKeys> job, CancellationToken cancellationToken) => dispatcher.SweepProcessKeysAsync(jobs.Name, cancellationToken);
}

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

    /// <summary>Every registered process's input.</summary>
    public IEnumerable<Type> Inputs => services.Select(d => d.ServiceType).Where(t => t.IsGenericType && t.GetGenericTypeDefinition() == typeof(IProcess<>))
        .Select(t => t.GenericTypeArguments[0]).Distinct();

    public Type? Find(string name) => _runs.Value.ContainsKey(name) ? Type.GetType(name, throwOnError: false) : null;

    public Func<IServiceProvider, object, ProcessContext, CancellationToken, Task> RunOf(string name) => _runs.Value[name];
}

internal static partial class Run
{
    /// <summary>
    /// A run that stopped on its token because IJobs.CancelAsync asked it to: the end the app asked for, not a failed attempt,
    /// so it's logged as cancelled and handed to Oxbow as a run not run, which Oxbow logs as no failure and its completer turns
    /// into the cancel the row's mark asks for, as for a run cancelled before it started. A run whose row had the mark when it
    /// was fetched never ran (JobTarget.Cancelled), so a mark there now is this attempt's, whenever its write began. A stop of
    /// any other cause (the node shutting down, a timeout) is Oxbow's as it was.
    /// </summary>
    /// <summary>
    /// A job's or a process's attempt, under a dev capture one call of its own: from the worker's first look at it to what Oxbow
    /// is told, a cancel's translation included, linked to the call that enqueued it. Who it runs as is told once it's restored,
    /// so an envelope that can't be restored is recorded too. The call an operation's attempt dispatches is recorded into it.
    /// </summary>
    /// <param name="jobs">The queue's data source, which names the queue the job is in.</param>
    /// <param name="id">The job's id, and <paramref name="attempt"/> this attempt's number: what its row's errors are recorded under.</param>
    /// <param name="name">The operation's name, or a process's as its job stores it (<paramref name="process"/>), read only under a capture.</param>
    internal static async Task TracedAsync(Dispatcher dispatcher, NpgsqlDataSource jobs, JsonElement metadata, long id, int attempt, string name, bool process,
        string? scope, Func<DevAttempt?, DevCapture?, Task> run, CancellationToken ct)
    {
        var traced = DevCapture.On ? DevCapture.Run(dispatcher.Dev, DevCallKind.Job, process ? DevAttempts.ProcessName(name) : name, process ? "process" : "job",
            principal: null, scope, DateTimeOffset.UtcNow, JobCall.Read(metadata), new DevJobRun(JobQueue.Of(jobs.ConnectionString), id, attempt)) : null;
        if (traced is null)
        {
            await run(null, null);
            return;
        }
        var dev = new DevAttempt(traced);
        Exception? ending = null;
        try
        {
            using (DevCapture.Enter(traced))
            {
                await run(dev, traced);
            }
        }
        catch (Exception e)
        {
            ending = e;
            throw;
        }
        finally
        {
            traced.EndRun(DevAttempts.Ending(ending, (ending is JobSnoozeException && dev.Cancelled) || (ending is OperationCanceledException && ct.IsCancellationRequested)),
                dev.Code);
        }
    }

    internal static async Task UnlessCancelledAsync(Func<Task> run, NpgsqlDataSource jobs, JobTable table, long id, ILogger log, CancellationToken ct,
        DevAttempt? dev = null)
    {
        try
        {
            await run();
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            if (!await CancelAskedAsync(jobs, table, id))
            {
                throw;
            }
            LogCancelled(log, id);
            dev?.Cancelled = true;
            throw JobTarget.Unrun;
        }
    }

    // Read with a token of its own: the run's has fired, which is why this asks.
    private static async Task<bool> CancelAskedAsync(NpgsqlDataSource jobs, JobTable table, long id)
    {
        using var asking = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        try
        {
            await using var read = jobs.CreateCommand($"select metadata ? '{OxbowSql.CancelRequested}' from {table.Name} where id = @id");
            read.Parameters.Add(new NpgsqlParameter<long>("id", id));
            return await read.ExecuteScalarAsync(asking.Token) is true;
        }
        catch (Exception e) when (e is NpgsqlException or OperationCanceledException)
        {
            return false;
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Job {JobId} was cancelled by IJobs.CancelAsync as it ran, and isn't run again.")]
    private static partial void LogCancelled(ILogger log, long jobId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Process job {JobId}'s partition was ended (" + LeveeErrors.PartitionEnded + "): nothing of it runs after, and it isn't run again.")]
    private static partial void LogPartitionEnded(ILogger log, long jobId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Process job {JobId} couldn't read whether its partition was ended: it snoozes and tries again, spending no attempt.")]
    private static partial void LogPartitionUnread(ILogger log, Exception exception, long jobId);

    /// <summary>
    /// A job's or a process's run, and what Oxbow is told of it: <paramref name="run"/> decides, in a DI scope of the run's own,
    /// disposed before what it decided is thrown, so no cleanup (the run's services, the job principals' lookup) can turn a
    /// cancellation into a retry, or hide that an attempt was superseded.
    /// </summary>
    private static async Task DecideAsync(IServiceScopeFactory scopes, ILogger log, string of, Func<IServiceProvider, Task<Exception?>> run)
    {
        Exception? ending;
        await using (var services = OwnedScope.Of(scopes, log, of))
        {
            try
            {
                ending = await run(services.ServiceProvider);
            }
            catch (Exception e)
            {
                ending = e;
            }
        }
        if (ending is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(ending);
        }
    }

    /// <summary>The caller a job or a process runs as, restored: whoever enqueued or started it, never someone else.</summary>
    internal static async Task<Principal> RestoreAsync(IServiceProvider services, string subject, bool system, string? scope, string asked,
        CancellationToken ct, bool member = false, string[]? access = null, bool guest = false, string? holder = null, string? parent = null, string? client = null)
    {
        // Queued before a blank subject was refused: it runs as no one, so it doesn't run.
        if (string.IsNullOrWhiteSpace(subject))
        {
            throw new JobCancelException($"It was {asked} by a principal with no subject, which nothing may run as now.");
        }
        var job = new JobPrincipal(subject, system, scope) { Member = member, Access = CredentialLimits.Read(access), Guest = guest, Holder = holder ?? "" };
        var principal = services.GetServices<IJobPrincipals>().FirstOrDefault() is { } restore ? await restore.RestoreAsync(job, ct) : job;
        // It runs as whoever asked for it, where they were: a lookup that now finds them elsewhere (a session switched tenant)
        // doesn't move the queued work there.
        if (principal.Subject != subject)
        {
            throw new JobCancelException($"Restored as another subject than the one who {asked} it.");
        }
        // A guest's work is held to the guest's own partition, its subject, so restored as anything else it would run unheld.
        if (guest && !Guests.Confined(principal))
        {
            throw new JobCancelException(JobChecks.GuestUnrestored.Format(asked, principal.GetType().Name));
        }
        // Restored holding exactly what it was enqueued holding, none included: one queued holding none (before 0.17 too) never
        // gains a holder's rows and credentials by its restorer.
        var held = string.IsNullOrWhiteSpace(holder) ? null : holder;
        if (Dispatcher.HeldBy(principal) is var restored && restored != held)
        {
            throw new JobCancelException(JobChecks.HolderUnrestored.Format(asked, principal.GetType().Name, held ?? "none", restored ?? "none"));
        }
        // Restored as the member alone: an IParentScopedPrincipal reads a parent's level by its credential, which the member's consent
        // never gave, and a delegate of another consent is held elsewhere or names another client.
        if (parent is not null && (principal is IParentScopedPrincipal or IDelegatePrincipal or IStaffDelegatePrincipal
            || principal is IParentDelegatePrincipal consented && (consented.ParentKey != parent || consented.Client != client)))
        {
            throw new JobCancelException(JobChecks.ParentUnrestored.Format(asked, principal.GetType().Name, parent,
                (principal as IParentScopedPrincipal)?.ParentKey ?? (principal as IParentDelegatePrincipal)?.ParentKey ?? "another consent"));
        }
        // A member's work is held to their membership as it runs, so restored as anything else it would run unheld.
        return !member || principal is IMemberPrincipal
            ? principal
            : throw new JobCancelException(JobChecks.MemberUnrestored.Format(asked, principal.GetType().Name));
    }

    /// <param name="dev">Under a dev capture, the attempt (<see cref="TracedAsync"/>): what it's linked to.</param>
    /// <param name="traced">Its record: told who it runs as, and its run as a step.</param>
    public static async Task ProcessAsync(IServiceScopeFactory scopes, Dispatcher dispatcher, ProcessInputs inputs, ILogger log,
        NpgsqlDataSource jobs, long id, JsonElement metadata, string process, JsonElement input, string subject, bool system, string? scope, bool unscoped, CredentialKind? credential,
        SubjectKind? kind, bool member, string[]? access, bool guest, DeliveryBound? bound, string? holder, int attempt, Attempt current, ActivityContext startedBy, ProcessEnd end,
        CancellationToken ct, DevAttempt? dev = null, DevCapture? traced = null)
    {
        if (Forged(id, metadata, subject, system, scope, unscoped, holder) is { } forged)
        {
            throw forged;
        }
        // A process runs where it was started, which is where its row says it may be cancelled from.
        if (JobTarget.Read(metadata) is { } target && (target.Key != scope || target.Unscoped != unscoped))
        {
            throw new JobCancelException(JobsRoleChecks.ForgedTarget.Format(id, scope ?? (unscoped ? "no one's" : "the platform's"),
                target.Key ?? (target.Unscoped ? "no one's" : "the platform's")));
        }
        if (JobTarget.Cancelled(metadata))
        {
            dev?.Cancelled = true;
            throw JobTarget.Unrun;
        }
        // A process started before stamps names its caller to Postgres from here, as its envelope (read here, sealed or not)
        // does, so its writes hold its attempt as any other's.
        await JobCaller.StampAsync(jobs, current.Jobs, id, metadata, new JobCaller(subject, system, scope, unscoped, holder), ct);
        var type = inputs.Find(process) ?? throw new JobCancelException($"No process takes {process}: renamed or removed since it was started.");
        await DecideAsync(scopes, log, type.Name, async services =>
        {
            // A run is no dispatched call, so its span is here: each step it sends is a child, and the run links to what started it.
            var before = Activity.Current;
            var activity = Telemetry.Start(type.Name, Telemetry.Links(startedBy), before, log);
            activity?.SetTag(Telemetry.Tag.Process, type.FullName);
            try
            {
                // The run as the caller handed it, a copy of its own: an IJobPrincipals that hands every run of one user the same
                // object would otherwise let a later run's confinement replace this one's.
                async Task<Exception?> RunAs(Principal restored)
                {
                    var principal = restored with { };
                    traced?.As(principal);
                    CredentialLimits.Keep(principal, CredentialLimits.Read(access), scope);
                    // Established as whoever started it was, whatever it's restored as.
                    Dispatcher.Credit(principal, credential);
                    Dispatcher.RecordAs(principal, kind);
                    // Held to where it was started, the platform's work aside, whichever way the principal reaches the dispatcher.
                    var held = scope is not null || unscoped ? new WorkScope(scope, ReadOnly: false) { Unscoped = unscoped, Holder = holder } : null;
                    if (held is not null)
                    {
                        Dispatcher.Confine(principal, held);
                    }
                    // Started by a delivery's handler: held where the delivery was too, which a platform's delivery's process isn't by its confinement.
                    bound?.Hold(principal);
                    // Each write the run sends, through its context or a helper it hands the principal to, is held to this attempt, so a
                    // run the rescuer has since taken over can't commit one. Held so, the principal is a process's run's: what it
                    // sends is held to what may run again (Sender.Process).
                    // The lock is taken in the write's own transaction, by a function of the owner's, so it lasts exactly as long as the
                    // write can still commit, whatever becomes of the worker's connections, and the app's role reads no job to take it.
                    async Task Lock(IServiceProvider sent, CancellationToken token)
                    {
                        var (connection, transaction) = sent.GetRequiredService<IAmbientTransaction>().Current
                            ?? throw new InvalidOperationException("A process's write has no transaction to hold to its attempt.");
                        await using var hold = connection.CreateCommand();
                        hold.Transaction = transaction;
                        hold.CommandText = $"select {current.Hold}(@job, @attempted)";
                        hold.Parameters.Add(new NpgsqlParameter<long>("job", current.Job));
                        hold.Parameters.Add(new NpgsqlParameter<DateTimeOffset>("attempted", current.AttemptedAt));
                        try
                        {
                            await hold.ExecuteNonQueryAsync(token);
                        }
                        catch (PostgresException superseded) when (superseded.SqlState == OxbowSql.Superseded)
                        {
                            throw new AttemptSuperseded(new JobAttemptSupersededException(current.Job));
                        }
                    }
                    var run = new ProcessRun(current.Jobs, current.Job, Lock, current.Seal, ends: end.Ending is not null, attempted: current.AttemptedAt)
                    {
                        Partition = held?.Partition,
                    };
                    Dispatcher.HoldToAttempt(principal, run);
                    // Before its body: a process queued before its partition ended runs none of it, what it does outside the store included.
                    if (held?.Partition is not null)
                    {
                        try
                        {
                            await dispatcher.PartitionEndedAsync(principal, held, ct);
                        }
                        // Never taken for the ending, nor for an attempt: a read that fails waits, whatever failed it.
                        catch (Exception e) when (e is not OperationCanceledException)
                        {
                            LogPartitionUnread(log, e, id);
                            return new JobSnoozeException(JobEndings.Wait);
                        }
                        if (run.Ended is { } before)
                        {
                            return new PartitionEndedRun(before, ran: false);
                        }
                    }
                    var context = new ProcessContext(principal, scope, attempt, dispatcher, current.Step, current.Seal is not null, run, current.Heartbeat,
                        new LongSteps(type.Name, services, held, current.HeartbeatInterval, log, ct));
                    var value = input.Deserialize(type, LeveeJson.Options)
                        ?? throw new JobCancelException($"{type.Name}'s stored input is empty.");
                    try
                    {
                        // A Composition service the run calls that sends as its own is refused, as one a delivery's hook calls is.
                        var running = traced is null ? 0 : DevCapture.Mark();
                        var returned = false;
                        try
                        {
                            using (bound is null ? null : (AmbientOperation.HookRestore?)AmbientOperation.Deliver(principal, type.Name))
                            {
                                await inputs.RunOf(process)(services, value, context, ct);
                            }
                            returned = true;
                        }
                        finally
                        {
                            traced?.Step(DevStepName.Handler, running, returned ? type.Name : $"{type.Name} threw");
                        }
                        return Partitioned(run, ending: null);
                    }
                    catch (Exception e)
                    {
                        return Partitioned(run, Ending(e));
                    }
                }
                if (end.Ending is { } ending)
                {
                    // Its end is recorded while its input still declares the discard it was started with; once that's changed, an end
                    // recorded is still its own, never run past.
                    if (JobDiscards.Of(type) is [var discard] && dispatcher.Catalog.Find(discard)?.Name == ending.Discard)
                    {
                        return await end.Endings.ProcessAsync(services, type, input, new JobEndCaller(subject, system, scope, credential, kind, member, access, guest, bound, holder),
                            ending, discard, end.Attempt, startedBy, RunAs, dev?.LinkedCall, ct);
                    }
                    if (await end.Endings.EndedAsync(end.Attempt, ct))
                    {
                        return null;
                    }
                }
                var ran = await RunAs(await RestoreAsync(services, subject, system, scope, "started", ct, member, access, guest, holder));
                if (ran is PartitionEndedRun partition)
                {
                    LogPartitionEnded(log, id);
                    dev?.Code = partition.Error.Code;
                    return Ending(partition.Error);
                }
                return ran;
            }
            finally
            {
                Telemetry.Stop(activity, before, log);
            }
        });
    }

    /// <summary>
    /// A process's run as its partition left it, whatever its body made of what its steps were answered: a superseded attempt's
    /// end is its rescuer's; else the partition's ending stands; else a step that couldn't read the partition snoozes the run.
    /// </summary>
    private static Exception? Partitioned(ProcessRun run, Exception? ending) =>
        ending is JobAttemptSupersededException ? ending
        : run.Ended is { } ended ? new PartitionEndedRun(ended, ran: true)
        : run.Unread ? new JobSnoozeException(ProcessContext.PartitionUnread)
        : ending;

    /// <summary>
    /// What Oxbow is told of a process's run that didn't return: a run whose attempt was superseded is its rescuer's, whatever
    /// else happened; a snooze runs it later; any other failure is retried.
    /// </summary>
    internal static Exception Ending(Exception ran) => ran switch
    {
        // Oxbow's own, so it ignores this attempt from here: its rescuer's run is the process now.
        AttemptSuperseded superseded => superseded.InnerException!,
        ProcessSnoozed snoozed => new JobSnoozeException(snoozed.Delay),
        _ => ran,
    };

    // Awaited inside, so a process that snoozes or throws before its first await fails its task, not its caller.
    internal static async Task StepAsync<TInput>(IServiceProvider services, object input, ProcessContext context, CancellationToken ct)
        where TInput : notnull =>
        await services.GetRequiredService<IProcess<TInput>>().RunAsync((TInput)input, context, ct);

    /// <summary>
    /// A job runs only as who its row says enqueued it, as the insert policy held that to the transaction's caller: one whose
    /// envelope names someone else (sealed, so Postgres couldn't read it) is refused, never run.
    /// </summary>
    // Whether the row names who enqueued it: every job of a kind made since stamps were kept does.
    private static bool Stamped(JsonElement metadata) => metadata.ValueKind == JsonValueKind.Object && metadata.TryGetProperty(OxbowSql.EnqueuedBy, out var by)
        && by.ValueKind == JsonValueKind.Object;

    internal static JobCancelException? Forged(long id, JsonElement metadata, string subject, bool system, string? scope, bool unscoped, string? holder, string? parent = null) =>
        JobCaller.Refusal(metadata, subject, system, scope, unscoped, holder, parent) is { } enqueuer
            ? new JobCancelException(JobsRoleChecks.ForgedEnqueuer.Format(id, $"{subject} (system: {system}, scope: {scope ?? "none"}{(holder is null ? "" : $", holder: {holder}")})", enqueuer))
            : null;

    /// <param name="dev">Under a dev capture, the attempt (<see cref="TracedAsync"/>): the call it dispatches takes its id.</param>
    /// <param name="traced">Its record while nothing is dispatched: told who it runs as once that's known.</param>
    public static Task OperationAsync(IServiceScopeFactory scopes, Dispatcher dispatcher, JobEndings endings, TimeProvider time, ILogger log, JobAttempt attempt,
        OperationEnvelope job, CancellationToken ct, DevAttempt? dev = null, DevCapture? traced = null)
    {
        if (Forged(attempt.Id, attempt.Metadata, job.Subject, job.System, job.Scope, unscoped: false, job.Holder, job.Parent) is { } forged)
        {
            return Task.FromException(forged);
        }
        if (JobTarget.Cancelled(attempt.Metadata))
        {
            dev?.Cancelled = true;
            return Task.FromException(JobTarget.Unrun);
        }
        var enqueuedBy = EnqueuedBy.Read(job.TraceParent);
        return DecideAsync(scopes, log, job.Operation, async services =>
        {
            // Held to what may run as a job now, before it runs: a job is delivered at least once, so an operation that has since
            // come to declare otherwise (Idempotency.None, or streaming) never runs from the queue, first delivery or a redelivery.
            var now = dispatcher.Catalog.Find(job.Operation);
            if (now is not null && Queued.Refusal(now.Name, now.Idempotency, now.Streams) is { } refused)
            {
                return new JobCancelException($"{refused} It was enqueued before it declared so, and isn't run.");
            }
            if (job.Ending is { } ending)
            {
                if (now is not null && JobDiscards.StillDeclared(dispatcher.Catalog, now, ending.Discard) is { } discard)
                {
                    return await endings.RunAsync(services, job, ending, now, discard, attempt, enqueuedBy, dev, ct);
                }
                // Its declaration gone or changed since it was queued: an end recorded is still the job's, never run past.
                if (await endings.EndedAsync(attempt, ct))
                {
                    return null;
                }
            }
            if (job.Deadline is { } due && time.GetUtcNow() > due)
            {
                dev?.Code = LeveeErrors.JobDeadlinePassed;
                return Ending(Error.Conflict(LeveeErrors.JobDeadlinePassed, "The job's deadline passed before it ran."));
            }
            // A copy of its own, established as whoever enqueued it was, whatever it's restored as: one IJobPrincipals hands
            // several runs alike can't carry another's.
            // Queued under a member's consent at a parent: whole, or not run at all.
            if (job.Parent is not null && (string.IsNullOrWhiteSpace(job.Parent) || string.IsNullOrWhiteSpace(job.Client) || job.Access is null || !job.Member
                || job.System || job.Guest || job.Ending is not null || job.Scope is not null || job.Holder is not null || !Stamped(attempt.Metadata)))
            {
                return new JobCancelException(JobChecks.ParentIncomplete.Format(attempt.Id));
            }
            var principal = await RestoreAsync(services, job.Subject, job.System, job.Scope, "enqueued", ct, job.Member, job.Access, job.Guest, job.Holder, job.Parent, job.Client) with { };
            traced?.As(principal);
            CredentialLimits.Keep(principal, CredentialLimits.Read(job.Access), job.Scope);
            ParentBound.Keep(principal, job.Parent, job.Client);
            Dispatcher.Credit(principal, job.Credential);
            Dispatcher.RecordAs(principal, job.Kind);
            // Enqueued by a delivery's handler: what its handler sends is held where the delivery was, as the handler's own sends were.
            job.Bound?.Hold(principal);
            // The dispatcher compares the scope it reads, once, with the one stored, and refuses a caller-scoped job moved elsewhere.
            var result = await dispatcher.SendJsonAsync(Entry.Job, job.Operation, job.Input, principal, job.Scope, enqueuedBy,
                new JobRun { Deadline = job.Deadline, Target = JobTarget.Read(attempt.Metadata) ?? job.Ending?.Scope, Attempt = dev }, ct);
            return result.IsSuccess ? null : Ending(result.Error);
        });
    }

    /// <summary>
    /// What Oxbow is told of a job whose operation failed: a refusal is final; a transient failure is retried, after the cause's
    /// own wait when it names one, since its writes in the platform rolled back and what it did outside is harmless to repeat.
    /// Told by its code and trace alone: Oxbow writes the exception's message into its span's status, before any listener of
    /// Levee's can take it off, and a failure's message is whatever the handler wrote (a value it refused, a person's name).
    /// </summary>
    internal static Exception Ending(Error error)
    {
        var refusal = JobFailures.Told(error.Code, error.Trace);
        return error switch
        {
            { Transient: false } => new JobCancelException(refusal),
            { RetryAfter: { } after } => new JobRetryException(after, refusal),
            _ => new OperationUnavailableException(refusal),
        };
    }

    /// <summary>The code the attempt before this one failed with, as <see cref="Ending(Error)"/> told Oxbow; null when it told none (a crash, a rescue).</summary>
    internal static string? Told(IReadOnlyList<AttemptError> errors)
    {
        var told = errors.Count == 0 ? "" : errors[^1].Error;
        var message = told.IndexOf(": ", StringComparison.Ordinal) is var at and >= 0 ? told[(at + 2)..] : told;
        var code = message.Split(' ', 2)[0];
        return System.Text.RegularExpressions.Regex.IsMatch(code, "^[a-z][a-z0-9_]*(\\.[a-z][a-z0-9_]*)*$") ? code : null;
    }
}

internal sealed class OperationUnavailableException(string message) : Exception(message);

/// <summary>A process's run its partition's ending stopped: before its body ran, or at a unit's open there since (<paramref name="ran"/>).</summary>
internal sealed class PartitionEndedRun(Error error, bool ran) : Exception(error.Message)
{
    public Error Error { get; } = error;

    public bool Ran { get; } = ran;
}
