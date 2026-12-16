using System.Collections.Concurrent;
using Levee.EntityFrameworkCore;
using Levee.Generated;
using Levee.Oxbow;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;
using Oxbow;
using Sample.Adapters;

namespace Levee.IntegrationTests;

/// <summary>
/// A job tries a failed operation again by the rule a client does, as far as the operation declares a repeat safe; a process
/// sends only what may run again; and what a job or a process decided, no cleanup changes.
/// </summary>
public sealed class JobRetryTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private IHost Build(bool principalsThatThrowOnCleanup = false, Logs? logs = null)
    {
        var builder = Host.CreateApplicationBuilder();
        if (logs is not null)
        {
            builder.Logging.AddProvider(logs);
        }
        builder.Configuration["Sample:BannedWords"] = "list";
        var services = builder.Services;
        services.AddSingleton(_ => NpgsqlDataSource.Create(postgres.App));
        services.AddDbContext<SampleDbContext>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));
        services.AddLeveeOperations(builder.Configuration);
        services.AddLeveePostgres<SampleDbContext>();
        services.AddLeveeOxbow(postgres.JobsSource, o => o.Queues["default"] = new QueueOptions { MaxWorkers = 2 }).AddLeveeJobs();
        services.AddSingleton<IAccessPolicy, TenantAccess>();
        services.AddScoped<CleanupThatThrows>();
        services.AddScoped<IAdmission, EnqueuesAsItAdmits>();
        // By hand, as a factory: a path to Oxbow's client LEVEE117 can't follow from the check.
        services.AddScoped(sp => new Ledger(sp.GetRequiredService<IOxbowClient>()));
        services.AddScoped<IAdmission, InsertsThroughWhatItHolds>();
        if (principalsThatThrowOnCleanup)
        {
            services.AddScoped<IJobPrincipals, PrincipalsThatThrowOnCleanup>();
        }
        return builder.Build();
    }

    private async Task<string> RunAsync(VendorWork work, Guid id, bool principalsThatThrowOnCleanup = false)
    {
        using var host = Build(principalsThatThrowOnCleanup);
        await host.StartAsync(Ct);
        var tenant = $"t{Guid.NewGuid():N}";
        var enqueued = await host.Services.GetRequiredService<Dispatcher>()
            .SendAsync(new EnqueueVendorWork(id, tenant, work), new Member($"ada@{tenant}", tenant), Ct);
        Assert.True(enqueued.IsSuccess, enqueued.Error?.Code);

        const string Ended = "select coalesce(max(state::text), '') from oxbow_job where args::text like '%' || $1 || '%' "
            + "and state in ('completed', 'cancelled', 'discarded')";
        var deadline = DateTime.UtcNow.AddSeconds(30);
        string state;
        while ((state = await postgres.TextAsync(Ended, id.ToString())) == "" && DateTime.UtcNow < deadline)
        {
            await Task.Delay(100, Ct);
        }
        await host.StopAsync(Ct);
        return state;
    }

    [Fact]
    public async Task A_job_that_acted_outside_the_platform_declaring_a_repeat_harmless_is_tried_again()
    {
        var id = Guid.CreateVersion7();

        var state = await RunAsync(VendorWork.UpsertThenWaitOnce, id);

        Assert.Equal("completed", state);
        Assert.Equal(2, Tries.Of[id]);
    }

    [Fact]
    public async Task A_job_that_only_wrote_in_the_platform_is_tried_again_after_a_transient_failure()
    {
        var id = Guid.CreateVersion7();

        var state = await RunAsync(VendorWork.WriteThenWaitOnce, id);

        Assert.Equal("completed", state);
        Assert.Equal(2, Tries.Of[id]);
    }

    /// <summary>
    /// A job's failure is told by its code, never its text: what a handler's error says (a value a constraint quoted, a
    /// person's name) reaches no span of Oxbow's, as even a listener made before Levee's reads it, the moment it stops.
    /// </summary>
    [Fact]
    public async Task A_failed_jobs_text_reaches_no_span_of_Oxbows_even_for_a_listener_made_first()
    {
        var told = new ConcurrentQueue<string>();
        var errored = 0;
        // Tests run at once: what this one enqueues is traced under its own root, and its jobs' spans are in that trace or linked to it.
        using var root = Traced.Root();
        var trace = root.TraceId;
        using var first = new System.Diagnostics.ActivityListener
        {
            ShouldListenTo = s => s.Name.StartsWith("Oxbow", StringComparison.Ordinal) || s.Name == LeveeTelemetry.ActivitySourceName,
            Sample = (ref System.Diagnostics.ActivityCreationOptions<System.Diagnostics.ActivityContext> _) => System.Diagnostics.ActivitySamplingResult.AllDataAndRecorded,
            // What an exporter reading as it's told copies: the span as it stops, before any later listener changes it.
            ActivityStopped = s =>
            {
                if (s.TraceId != trace && !s.Links.Any(l => l.Context.TraceId == trace))
                {
                    return;
                }
                if (s.Status == System.Diagnostics.ActivityStatusCode.Error && s.Source.Name.StartsWith("Oxbow", StringComparison.Ordinal))
                {
                    Interlocked.Increment(ref errored);
                }
                foreach (var text in new[] { s.StatusDescription ?? "" }.Concat(s.TagObjects.Select(t => $"{t.Value}")).Concat(s.Events.SelectMany(e => e.Tags.Select(t => $"{t.Value}"))))
                {
                    told.Enqueue(text);
                }
            },
        };
        System.Diagnostics.ActivitySource.AddActivityListener(first);

        await RunAsync(VendorWork.WriteThenWaitOnce, Guid.CreateVersion7());
        await RunAsync(VendorWork.RefusedForGood, Guid.CreateVersion7());

        Assert.True(errored > 0);
        foreach (var text in new[] { "Try again shortly.", "It never will." })
        {
            Assert.All(told, t => Assert.DoesNotContain(text, t, StringComparison.Ordinal));
        }
    }

    [Fact]
    public async Task A_job_refused_for_good_is_cancelled_whatever_the_cleanup_of_what_ran_it_does()
    {
        var id = Guid.CreateVersion7();

        var state = await RunAsync(VendorWork.RefusedForGood, id, principalsThatThrowOnCleanup: true);

        Assert.Equal("cancelled", state);
        Assert.Equal(1, Tries.Of[id]);
    }

    [Fact]
    public async Task A_process_that_returned_is_done_whatever_its_cleanup_does()
    {
        var id = Guid.CreateVersion7();

        var state = await RunAsync(VendorWork.ProcessReturnsAndCleanupThrows, id);

        Assert.Equal("completed", state);
        Assert.Equal(1, Tries.Of[id]);
    }

    [Fact]
    public async Task A_process_sends_only_what_may_run_again()
    {
        var id = Guid.CreateVersion7();

        var state = await RunAsync(VendorWork.ProcessSendsWhatMayNotRunAgain, id);

        Assert.Equal("completed", state);
        Assert.False(Tries.Of.ContainsKey(id));
        Assert.Equal(ErrorKind.Internal, OnceAnswered.Of[id]);
    }

    [Fact]
    public async Task A_job_whose_operation_has_since_come_to_declare_a_repeat_unsafe_is_cancelled_before_it_runs()
    {
        using var host = Build();
        var tenant = $"t{Guid.NewGuid():N}";
        var id = Guid.CreateVersion7();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var input = ContractWire.Snapshot(dispatcher.Catalog.Find(typeof(WriteNeverTwice))!, new WriteNeverTwice(id, tenant)).Value.Wire;
        // Queued when it declared a repeat safe, as an earlier build's IJobs would have (a row from before the jobs role, which no policy stamped); it declares Idempotency.None now.
        var queuer = Host.CreateApplicationBuilder();
        queuer.Services.AddSingleton(_ => NpgsqlDataSource.Create(postgres.Jobs));
        queuer.Services.AddOxbow();
        using (var earlier = queuer.Build())
        {
            await earlier.Services.GetRequiredService<IOxbowClient>().InsertAsync(new OperationJob("probe.write_never_twice", input, $"ada@{tenant}", false, tenant),
                cancellationToken: Ct);
        }

        await host.StartAsync(Ct);
        const string Ended = "select coalesce(max(state::text), '') from oxbow_job where args::text like '%' || $1 || '%' "
            + "and state in ('completed', 'cancelled', 'discarded')";
        var deadline = DateTime.UtcNow.AddSeconds(30);
        string state;
        while ((state = await postgres.TextAsync(Ended, id.ToString())) == "" && DateTime.UtcNow < deadline)
        {
            await Task.Delay(100, Ct);
        }
        await host.StopAsync(Ct);

        Assert.Equal("cancelled", state);
        Assert.False(Tries.Of.ContainsKey(id));
    }

    [Fact]
    public async Task An_admission_enqueues_nothing_and_what_it_checks_commits_nothing()
    {
        var logs = new Logs();
        using var host = Build(logs: logs);
        await host.StartAsync(Ct);
        var tenant = $"t{Guid.NewGuid():N}";
        var id = Guid.CreateVersion7();

        var checkedWrite = await host.Services.GetRequiredService<Dispatcher>()
            .SendAsync(new EnqueuedByItsAdmission(id, tenant), new Member($"ada@{tenant}", tenant), Ct);
        await host.StopAsync(Ct);

        Assert.Equal(ErrorKind.Internal, checkedWrite.Error!.Kind);
        Assert.Equal(0, await postgres.CountAsync("select count(*) from oxbow_job where args::text like '%' || $1 || '%'", id.ToString()));
        Assert.Contains(logs.Entries, e => e.Exception?.Message.StartsWith(
            "A job is enqueued only from an operation's handler, as it runs, in its transaction: probe.enqueued_by_its_admission's handler isn't what's running",
            StringComparison.Ordinal) == true && e.Exception.Message.EndsWith(". Fix: call it from the handler, awaited before it returns.", StringComparison.Ordinal));
    }

    [Fact]
    public async Task An_admission_reaching_oxbows_client_by_a_path_the_build_cant_see_inserts_nothing()
    {
        using var host = Build();
        await host.StartAsync(Ct);
        var tenant = $"t{Guid.NewGuid():N}";
        var id = Guid.CreateVersion7();

        var checkedWrite = await host.Services.GetRequiredService<Dispatcher>()
            .SendAsync(new InsertedByItsAdmission(id, tenant), new Member($"ada@{tenant}", tenant), Ct);
        await host.StopAsync(Ct);

        Assert.Equal(ErrorKind.Internal, checkedWrite.Error!.Kind);
        Assert.Equal(0, await postgres.CountAsync("select count(*) from oxbow_job where args::text like '%' || $1 || '%'", id.ToString()));
    }

    [Fact]
    public async Task An_operation_declaring_only_a_vendors_effect_inserts_nothing_through_oxbows_client()
    {
        var logs = new Logs();
        using var host = Build(logs: logs);
        await host.StartAsync(Ct);
        var tenant = $"t{Guid.NewGuid():N}";
        var id = Guid.CreateVersion7();

        var inserted = await host.Services.GetRequiredService<Dispatcher>().SendAsync(new InsertedOutside(id, tenant), new Member($"ada@{tenant}", tenant), Ct);
        await host.StopAsync(Ct);

        Assert.Equal(ErrorKind.Internal, inserted.Error!.Kind);
        Assert.Contains(logs.Entries, e => e.Exception?.Message == JobChecks.InsertedWithoutWrite.Format("probe.inserted_outside"));
        Assert.Equal(0, await postgres.CountAsync("select count(*) from oxbow_job where args::text like '%' || $1 || '%'", id.ToString()));
    }

    /// <summary>What Levee hands Oxbow of a failed job is the code and trace alone, so its text is never on Oxbow's span to take off.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_failed_jobs_ending_carries_its_code_and_trace_never_its_message(bool transient)
    {
        var error = (transient ? Error.Unavailable("probe.slow", "Ada's card 4242 was slow.") : Error.Conflict("probe.never", "Ada's card 4242 never will.")) with { Trace = "abc123" };

        var ending = Run.Ending(error);

        Assert.Equal($"{error.Code} (trace abc123)", ending.Message);
    }

    [Fact]
    public void A_run_superseded_is_its_rescuers_whatever_else_failed()
    {
        var superseded = new InvalidOperationException("Oxbow's own: the attempt was superseded");
        var failed = new InvalidOperationException("after the step");

        Assert.Same(superseded, Run.Ending(new AttemptSuperseded(superseded)));
        Assert.IsType<JobSnoozeException>(Run.Ending(new ProcessSnoozed(TimeSpan.FromSeconds(1), "ada")));
        Assert.Same(failed, Run.Ending(failed));
    }
}

public enum VendorWork
{
    UpsertThenWaitOnce,
    WriteThenWaitOnce,
    RefusedForGood,
    ProcessReturnsAndCleanupThrows,
    ProcessSendsWhatMayNotRunAgain,
}

/// <summary>How many times each job's handler ran, by its id: for one that acts outside, how often that reached the vendor.</summary>
internal static class Tries
{
    public static readonly ConcurrentDictionary<Guid, int> Of = new();

    public static int Count(Guid id) => Of.AddOrUpdate(id, 1, (_, n) => n + 1);
}

/// <summary>What a process's send of an operation that may not run again was answered, by its id.</summary>
internal static class OnceAnswered
{
    public static readonly ConcurrentDictionary<Guid, ErrorKind?> Of = new();
}

[Operation("probe.enqueue_vendor_work", "member", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record EnqueueVendorWork(Guid Id, string Tenant, VendorWork Work) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class EnqueueVendorWorkHandler(IJobs jobs) : IOperationHandler<EnqueueVendorWork, Unit>
{
    public async Task<Result<Unit>> HandleAsync(EnqueueVendorWork operation, OperationContext context, CancellationToken ct)
    {
        if (operation.Work is VendorWork.ProcessReturnsAndCleanupThrows or VendorWork.ProcessSendsWhatMayNotRunAgain)
        {
            await jobs.StartAsync(new VendorProcessInput(operation.Id, operation.Tenant, operation.Work), null, ct);
            return Unit.Value;
        }
        IOperation job = operation.Work switch
        {
            VendorWork.UpsertThenWaitOnce => new UpsertContact(operation.Id, operation.Tenant),
            VendorWork.RefusedForGood => new RefusedForGood(operation.Id, operation.Tenant),
            _ => new WriteThenWait(operation.Id, operation.Tenant),
        };
        var queued = await jobs.EnqueueAsync(job, null, ct);
        return queued.IsSuccess ? Unit.Value : queued.Error;
    }
}

/// <summary>An upsert by key at the vendor, harmless to repeat: fails transiently once, then succeeds.</summary>
[Operation("probe.upsert_contact", "member", Effects = Effects.Write | Effects.External, Idempotency = Idempotency.Idempotent, Errors = ["probe.vendor_slow"])]
public sealed record UpsertContact(Guid Id, string Tenant) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class UpsertContactHandler : IOperationHandler<UpsertContact, Unit>
{
    public Task<Result<Unit>> HandleAsync(UpsertContact operation, OperationContext context, CancellationToken ct) =>
        Task.FromResult<Result<Unit>>(Tries.Count(operation.Id) == 1
            ? Error.Unavailable("probe.vendor_slow", "Try again shortly.", TimeSpan.FromMilliseconds(100))
            : Unit.Value);
}

/// <summary>A write inside the platform alone, refused if repeated: its failed try rolled back, so it's tried again.</summary>
[Operation("probe.write_then_wait", "member", Effects = Effects.Write, Idempotency = Idempotency.Conflicts, Errors = ["probe.store_slow"])]
public sealed record WriteThenWait(Guid Id, string Tenant) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class WriteThenWaitHandler : IOperationHandler<WriteThenWait, Unit>
{
    public Task<Result<Unit>> HandleAsync(WriteThenWait operation, OperationContext context, CancellationToken ct) =>
        Task.FromResult<Result<Unit>>(Tries.Count(operation.Id) == 1
            ? Error.Unavailable("probe.store_slow", "Try again shortly.", TimeSpan.FromMilliseconds(100))
            : Unit.Value);
}

/// <summary>A write refused for good: its job is cancelled with the refusal.</summary>
[Operation("probe.refused_for_good", "member", Effects = Effects.Write, Idempotency = Idempotency.Idempotent, Errors = ["probe.never"])]
public sealed record RefusedForGood(Guid Id, string Tenant) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class RefusedForGoodHandler : IOperationHandler<RefusedForGood, Unit>
{
    public Task<Result<Unit>> HandleAsync(RefusedForGood operation, OperationContext context, CancellationToken ct)
    {
        Tries.Count(operation.Id);
        return Task.FromResult<Result<Unit>>(Error.Conflict("probe.never", "It never will."));
    }
}

/// <summary>A write that must never run twice: what a process, which runs at least once, can't send.</summary>
[Operation("probe.write_never_twice", "member", Effects = Effects.Write, Idempotency = Idempotency.None)]
public sealed record WriteNeverTwice(Guid Id, string Tenant) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class WriteNeverTwiceHandler : IOperationHandler<WriteNeverTwice, Unit>
{
    public Task<Result<Unit>> HandleAsync(WriteNeverTwice operation, OperationContext context, CancellationToken ct)
    {
        Tries.Count(operation.Id);
        return Task.FromResult<Result<Unit>>(Unit.Value);
    }
}

public sealed record VendorProcessInput(Guid Id, string Tenant, VendorWork Work);

/// <summary>Counts its run, then returns with a dependency whose cleanup throws; or sends what may not run again, and keeps its answer.</summary>
internal sealed class VendorProcess(CleanupThatThrows cleanup) : IProcess<VendorProcessInput>
{
    public async Task RunAsync(VendorProcessInput input, ProcessContext context, CancellationToken ct)
    {
        _ = cleanup; // Held for the run's scope, which disposes it.
        if (input.Work == VendorWork.ProcessReturnsAndCleanupThrows)
        {
            Tries.Count(input.Id);
            return;
        }
        var sent = await context.SendAsync(new WriteNeverTwice(input.Id, input.Tenant), ct);
        OnceAnswered.Of[input.Id] = sent.IsSuccess ? null : sent.Error.Kind;
    }
}

/// <summary>A scoped service whose disposal throws, as the scope that holds it is disposed.</summary>
internal sealed class CleanupThatThrows : IDisposable
{
    public void Dispose() => throw new InvalidOperationException("a cleanup, failing");
}

/// <summary>Restores a job's caller as itself, held in the run's scope, whose cleanup throws.</summary>
internal sealed class PrincipalsThatThrowOnCleanup : IJobPrincipals, IDisposable
{
    public ValueTask<Principal> RestoreAsync(JobPrincipal job, CancellationToken ct) => ValueTask.FromResult<Principal>(job);

    public void Dispose() => throw new InvalidOperationException("a cleanup, failing");
}

/// <summary>A write whose admission tries to enqueue a job as it checks it.</summary>
[Operation("probe.enqueued_by_its_admission", "member", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record EnqueuedByItsAdmission(Guid Id, string Tenant) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class EnqueuedByItsAdmissionHandler : IOperationHandler<EnqueuedByItsAdmission, Unit>
{
    public Task<Result<Unit>> HandleAsync(EnqueuedByItsAdmission operation, OperationContext context, CancellationToken ct) =>
        Task.FromResult<Result<Unit>>(Unit.Value);
}

/// <summary>Enqueues a job as it admits an <see cref="EnqueuedByItsAdmission"/>: what a check never does.</summary>
internal sealed class EnqueuesAsItAdmits(IJobs jobs) : IAdmission
{
    public async Task<Error?> AdmitAsync(IOperation operation, OperationContext context, CancellationToken ct)
    {
        if (operation is EnqueuedByItsAdmission { Id: var id, Tenant: var tenant })
        {
            await jobs.EnqueueAsync(new WriteThenWait(id, tenant), null, ct);
        }
        return null;
    }
}

/// <summary>A write whose admission inserts a job straight through Oxbow's client, held by what it holds.</summary>
[Operation("probe.inserted_by_its_admission", "member", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record InsertedByItsAdmission(Guid Id, string Tenant) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class InsertedByItsAdmissionHandler : IOperationHandler<InsertedByItsAdmission, Unit>
{
    public Task<Result<Unit>> HandleAsync(InsertedByItsAdmission operation, OperationContext context, CancellationToken ct) =>
        Task.FromResult<Result<Unit>>(Unit.Value);
}

/// <summary>An operation declaring only a vendor's effect that inserts a job straight through Oxbow's client: writable, and declaring no write.</summary>
[Operation("probe.inserted_outside", "member", Effects = Effects.External, Idempotency = Idempotency.Idempotent)]
public sealed record InsertedOutside(Guid Id, string Tenant) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class InsertedOutsideHandler(Ledger ledger) : IOperationHandler<InsertedOutside, Unit>
{
    public async Task<Result<Unit>> HandleAsync(InsertedOutside operation, OperationContext context, CancellationToken ct)
    {
        await ledger.InsertAsync(operation.Id, operation.Tenant, ct);
        return Unit.Value;
    }
}

/// <summary>Holds Oxbow's client, registered by a factory the build can't follow.</summary>
internal sealed class Ledger(IOxbowClient oxbow)
{
    public Task InsertAsync(Guid id, string tenant, CancellationToken ct) =>
        oxbow.InsertAsync(new OperationJob("probe.write_then_wait", System.Text.Json.JsonSerializer.SerializeToElement(new WriteThenWait(id, tenant), LeveeJson.Options),
            $"ada@{tenant}", false, tenant), cancellationToken: ct);
}

/// <summary>Inserts a job as it admits an <see cref="InsertedByItsAdmission"/>, through what it holds.</summary>
internal sealed class InsertsThroughWhatItHolds(Ledger ledger) : IAdmission
{
    public async Task<Error?> AdmitAsync(IOperation operation, OperationContext context, CancellationToken ct)
    {
        if (operation is InsertedByItsAdmission { Id: var id, Tenant: var tenant })
        {
            await ledger.InsertAsync(id, tenant, ct);
        }
        return null;
    }
}
