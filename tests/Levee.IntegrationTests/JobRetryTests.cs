using System.Collections.Concurrent;
using Levee.EntityFrameworkCore;
using Levee.Generated;
using Levee.Oxbow;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;
using Oxbow;
using Sample.Adapters;

namespace Levee.IntegrationTests;

/// <summary>A job tries a failed operation again by the rule a client does: only as far as the operation declares a repeat safe.</summary>
public sealed class JobRetryTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private IHost Build()
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration["Sample:BannedWords"] = "list";
        var services = builder.Services;
        services.AddSingleton(_ => NpgsqlDataSource.Create(postgres.App));
        services.AddDbContext<SampleDbContext>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));
        services.AddLeveeOperations(builder.Configuration);
        services.AddLeveePostgres<SampleDbContext>();
        services.AddLeveeOxbow(o => o.Queues["default"] = new QueueOptions { MaxWorkers = 2 }).AddLeveeJobs();
        services.AddSingleton<IAccessPolicy, TenantAccess>();
        services.AddScoped<CleanupThatThrows>();
        return builder.Build();
    }

    private async Task<string> RunAsync(VendorWork work, Guid id)
    {
        using var host = Build();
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

    [Theory]
    [InlineData(VendorWork.ChargeThenBreak)]
    [InlineData(VendorWork.ChargeThenWait)]
    public async Task A_job_that_acted_outside_the_platform_and_failed_is_never_tried_again_unless_it_declares_a_repeat_harmless(VendorWork work)
    {
        var id = Guid.CreateVersion7();

        var state = await RunAsync(work, id);

        Assert.Equal("cancelled", state);
        Assert.Equal(1, Tries.Of[id]);
        Assert.Contains("isn't tried again", await postgres.TextAsync("select errors::text from oxbow_job where args::text like '%' || $1 || '%'", id.ToString()),
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_job_that_acted_outside_the_platform_and_declares_a_repeat_harmless_is_tried_again()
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

    [Theory]
    [InlineData(VendorWork.ProcessChargeThenFail)]
    [InlineData(VendorWork.ProcessChargeThenSnooze)]
    public async Task A_process_whose_step_acted_outside_the_platform_and_failed_isnt_run_again_to_send_it_twice(VendorWork work)
    {
        var id = Guid.CreateVersion7();

        var state = await RunAsync(work, id);

        Assert.Equal("cancelled", state);
        Assert.Equal(1, Tries.Of[id]);
        Assert.Contains("the process isn't run again",
            await postgres.TextAsync("select errors::text from oxbow_job where args::text like '%' || $1 || '%'", id.ToString()), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(VendorWork.ProcessChargeThenFailAndCleanupThrows)]
    [InlineData(VendorWork.ProcessChargeThenSnoozeAndCleanupThrows)]
    public async Task A_process_whose_last_run_ends_with_a_cleanup_that_throws_is_still_never_run_again(VendorWork work)
    {
        var id = Guid.CreateVersion7();

        var state = await RunAsync(work, id);

        Assert.Equal("cancelled", state);
        Assert.Equal(1, Tries.Of[id]);
    }

    [Fact]
    public void A_run_superseded_is_its_rescuers_whatever_else_failed_and_a_run_that_returned_is_done()
    {
        var superseded = new InvalidOperationException("Oxbow's own: the attempt was superseded");

        Assert.Same(superseded, Run.Ending(new AttemptSuperseded(superseded), last: "a charge that can't run again"));
        Assert.Null(Run.Ending(null, last: "a charge that can't run again"));
        Assert.IsType<JobCancelException>(Run.Ending(new InvalidOperationException("after the charge"), last: "a charge that can't run again"));
    }

    [Fact]
    public async Task A_process_whose_step_declares_a_repeat_harmless_is_run_again_and_finishes()
    {
        var id = Guid.CreateVersion7();

        var state = await RunAsync(VendorWork.ProcessUpsertThenSnooze, id);

        Assert.Equal("completed", state);
        Assert.Equal(2, Tries.Of[id]);
    }
}

public enum VendorWork
{
    ChargeThenBreak,
    ChargeThenWait,
    UpsertThenWaitOnce,
    WriteThenWaitOnce,
    ProcessChargeThenFail,
    ProcessChargeThenSnooze,
    ProcessUpsertThenSnooze,
    ProcessChargeThenFailAndCleanupThrows,
    ProcessChargeThenSnoozeAndCleanupThrows,
}

/// <summary>How many times each job's handler ran, by its id: for one that acts outside, how often that reached the vendor.</summary>
internal static class Tries
{
    public static readonly ConcurrentDictionary<Guid, int> Of = new();

    public static int Count(Guid id) => Of.AddOrUpdate(id, 1, (_, n) => n + 1);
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
        if (operation.Work is VendorWork.ProcessChargeThenFail or VendorWork.ProcessChargeThenSnooze or VendorWork.ProcessUpsertThenSnooze)
        {
            await jobs.StartAsync(new VendorProcessInput(operation.Id, operation.Tenant, operation.Work), null, ct);
            return Unit.Value;
        }
        if (operation.Work is VendorWork.ProcessChargeThenFailAndCleanupThrows or VendorWork.ProcessChargeThenSnoozeAndCleanupThrows)
        {
            await jobs.StartAsync(new CleanupProcessInput(operation.Id, operation.Tenant, operation.Work == VendorWork.ProcessChargeThenSnoozeAndCleanupThrows), null, ct);
            return Unit.Value;
        }
        IOperation job = operation.Work switch
        {
            VendorWork.ChargeThenBreak or VendorWork.ChargeThenWait => new ChargeCard(operation.Id, operation.Tenant, operation.Work == VendorWork.ChargeThenBreak),
            VendorWork.UpsertThenWaitOnce => new UpsertContact(operation.Id, operation.Tenant),
            _ => new WriteThenWait(operation.Id, operation.Tenant),
        };
        var queued = await jobs.EnqueueAsync(job, null, ct);
        return queued.IsSuccess ? Unit.Value : queued.Error;
    }
}

/// <summary>A charge, then a failure: a bug in what follows it, or a transient one with a short wait.</summary>
[Operation("probe.charge_card", "member", Effects = Effects.Write | Effects.External, Idempotency = Idempotency.Conflicts, Errors = ["probe.vendor_slow"])]
public sealed record ChargeCard(Guid Id, string Tenant, bool Breaks) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class ChargeCardHandler : IOperationHandler<ChargeCard, Unit>
{
    public Task<Result<Unit>> HandleAsync(ChargeCard operation, OperationContext context, CancellationToken ct)
    {
        Tries.Count(operation.Id);
        return operation.Breaks
            ? throw new InvalidOperationException("the charge went through, and then this broke")
            : Task.FromResult<Result<Unit>>(Error.Unavailable("probe.vendor_slow", "Try again shortly.", TimeSpan.FromMilliseconds(100)));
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

public sealed record VendorProcessInput(Guid Id, string Tenant, VendorWork Work);

/// <summary>Sends its vendor work from a step, then fails the run or snoozes when it failed: as a process written from the top does.</summary>
internal sealed class VendorProcess : IProcess<VendorProcessInput>
{
    public async Task RunAsync(VendorProcessInput input, ProcessContext context, CancellationToken ct)
    {
        var sent = await context.StepAsync("send", token => input.Work == VendorWork.ProcessUpsertThenSnooze
            ? context.SendAsync(new UpsertContact(input.Id, input.Tenant), token)
            : context.SendAsync(new ChargeCard(input.Id, input.Tenant, Breaks: true), token), ct);
        if (sent.IsSuccess)
        {
            return;
        }
        if (input.Work != VendorWork.ProcessChargeThenFail)
        {
            context.Snooze(TimeSpan.FromMilliseconds(100));
        }
        throw new InvalidOperationException($"{sent.Error.Code}: {sent.Error.Message}");
    }
}

public sealed record CleanupProcessInput(Guid Id, string Tenant, bool Snoozes);

/// <summary>A scoped service of the process's whose disposal throws, as its run's scope is disposed.</summary>
internal sealed class CleanupThatThrows : IDisposable
{
    public void Dispose() => throw new InvalidOperationException("a cleanup, failing");
}

/// <summary>Sends a charge from a step that fails, then fails the run or snoozes, with a dependency whose cleanup throws.</summary>
internal sealed class CleanupProcess(CleanupThatThrows cleanup) : IProcess<CleanupProcessInput>
{
    public async Task RunAsync(CleanupProcessInput input, ProcessContext context, CancellationToken ct)
    {
        _ = cleanup; // Held for the run's scope, which disposes it.
        var sent = await context.StepAsync("send", token => context.SendAsync(new ChargeCard(input.Id, input.Tenant, Breaks: true), token), ct);
        if (input.Snoozes)
        {
            context.Snooze(TimeSpan.FromMilliseconds(100));
        }
        throw new InvalidOperationException($"{sent.Error?.Code}: the charge failed");
    }
}
