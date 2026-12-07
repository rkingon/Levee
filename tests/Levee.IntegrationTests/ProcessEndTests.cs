using System.Collections.Concurrent;
using Levee.EntityFrameworkCore;
using Levee.Generated;
using Levee.Http;
using Levee.Oxbow;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;
using Oxbow;
using Sample.Adapters;

namespace Levee.IntegrationTests;

/// <summary>
/// A process whose input declares a discard ends once, as a job does, as the app's own role: its success recorded as its run
/// returns, or its end decided once its attempts are spent (or it's refused) and its discard delivered once, as its caller in
/// the scope it was started in.
/// </summary>
public sealed class ProcessEndTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>, IDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly MeterWire _wire = new();

    public void Dispose() => _wire.Dispose();

    private IHost Build(bool seal = false)
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration["Sample:BannedWords"] = "none";
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(postgres.App));
        builder.Services.AddDbContext<SampleDbContext>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));
        builder.Services.AddLeveeOperations(builder.Configuration);
        builder.Services.AddLeveePostgres<SampleDbContext>();
        builder.Services.AddDataProtection();
        builder.Services.AddLeveeOxbow(postgres.JobsSource, o => o.Queues["default"] = new QueueOptions { MaxWorkers = 4 })
            .AddLeveeJobs(sealSecrets: seal).AddArgsEncryption(o => o.UniqueKeySecret = PostgresFixture.UniqueKeySecret);
        builder.Services.AddSingleton<IRetryPolicy, RetrySoon>();
        builder.Services.AddSingleton<IAccessPolicy, TenantAccess>();
        builder.Services.AddScoped<IJobPrincipals, RestoreOrRefuse>();
        builder.Services.AddLeveeProvider<MeterApi>(http => http.BaseAddress = new Uri("https://meter.test/"), o => o.RetryDelay = TimeSpan.Zero)
            .ConfigurePrimaryHttpMessageHandler(() => _wire);
        return builder.Build();
    }

    private static (string Tenant, Member Member) NewTenant(string who = "ada")
    {
        var tenant = $"t{Guid.CreateVersion7():N}";
        return (tenant, new Member($"{who}@{tenant}", tenant));
    }

    private static async Task<long> StartAsync(IHost host, Member member, Guid id, GiveUp work, int maxAttempts = 2)
    {
        var started = await host.Services.GetRequiredService<Dispatcher>()
            .SendAsync(new StartGivingUp(id, member.Subject[(member.Subject.IndexOf('@', StringComparison.Ordinal) + 1)..], work, maxAttempts), member, Ct);
        Assert.True(started.IsSuccess, started.Error?.Code);
        return started.Value;
    }

    private Task<string> EndAsync(long job) =>
        postgres.TextAsync("select coalesce(max(state || coalesce('|' || refused, '')), '') from levee_job_end where job_id = $1 and job_table = 'public.oxbow_job'::regclass", job);

    private async Task<string> EndedAsync(long job)
    {
        await StepHosts.EventuallyAsync(async () => await EndAsync(job) is "succeeded" or "discarded" || (await EndAsync(job)).StartsWith("discard_refused", StringComparison.Ordinal));
        return await EndAsync(job);
    }

    [Fact]
    public async Task A_process_whose_attempts_are_spent_is_discarded_once_with_its_code()
    {
        using var host = Build();
        await host.StartAsync(Ct);
        var (_, ada) = NewTenant();
        var id = Guid.CreateVersion7();

        var job = await StartAsync(host, ada, id, GiveUp.Fails, maxAttempts: 2);

        Assert.Equal("discarded", await EndedAsync(job));
        Assert.Equal(2, GaveUp.Ran[id]);
        Assert.Equal([(JobEnd.AttemptsSpent, "probe.vendor_down", 2, false)], GaveUp.Of(id));
        // Oxbow keeps a few attempts past the app's, for runs that crash before deciding.
        Assert.Equal("5", await postgres.TextAsync("select max_attempts::text from oxbow_job where id = $1", job));
        await host.StopAsync(Ct);
    }

    [Fact]
    public async Task A_process_that_returns_records_its_success_and_sends_no_discard()
    {
        using var host = Build();
        await host.StartAsync(Ct);
        var (_, ada) = NewTenant();
        var id = Guid.CreateVersion7();

        var job = await StartAsync(host, ada, id, GiveUp.Returns);

        Assert.Equal("succeeded", await EndedAsync(job));
        Assert.Empty(GaveUp.Of(id));
        await host.StopAsync(Ct);
    }

    [Fact]
    public async Task A_snooze_is_no_attempt_and_a_process_that_snoozes_then_returns_succeeds()
    {
        using var host = Build();
        await host.StartAsync(Ct);
        var (_, ada) = NewTenant();
        var id = Guid.CreateVersion7();

        var job = await StartAsync(host, ada, id, GiveUp.SnoozesThenReturns, maxAttempts: 1);

        Assert.Equal("succeeded", await EndedAsync(job));
        Assert.Equal(2, GaveUp.Ran[id]);
        Assert.Empty(GaveUp.Of(id));
        await host.StopAsync(Ct);
    }

    /// <summary>A caller its restorer no longer restores as who started it: refused for good with none of the app's code run.</summary>
    [Fact]
    public async Task A_process_whose_caller_isnt_restored_is_refused_and_sends_nothing()
    {
        using var host = Build();
        await host.StartAsync(Ct);
        var (_, gone) = NewTenant("gone");
        var id = Guid.CreateVersion7();

        var job = await StartAsync(host, gone, id, GiveUp.Returns);

        Assert.Equal("discard_refused|unauthenticated", await EndedAsync(job));
        Assert.False(GaveUp.Ran.ContainsKey(id));
        Assert.Empty(GaveUp.Of(id));
        await host.StopAsync(Ct);
    }

    /// <summary>A billed send its run made names its job, so the end says it may have reached its vendor.</summary>
    [Fact]
    public async Task A_process_that_billed_a_vendor_before_giving_up_says_its_send_may_have_reached_it()
    {
        using var host = Build();
        await host.StartAsync(Ct);
        var (_, ada) = NewTenant();
        var id = Guid.CreateVersion7();
        _wire.Answers("p-1", 1m).Answers("p-1", 1m);

        var job = await StartAsync(host, ada, id, GiveUp.BillsThenFails, maxAttempts: 2);

        Assert.Equal("discarded", await EndedAsync(job));
        Assert.Equal([(JobEnd.AttemptsSpent, "probe.vendor_down", 2, true)], GaveUp.Of(id));
        await host.StopAsync(Ct);
    }

    /// <summary>A run queued with a discard its input no longer declares, and no end recorded yet: it runs as a process without one.</summary>
    [Fact]
    public async Task A_process_queued_with_a_discard_no_longer_declared_runs_as_one_without()
    {
        using var host = Build();
        var (_, ada) = NewTenant();
        var id = Guid.CreateVersion7();

        var job = await StartAsync(host, ada, id, GiveUp.Fails, maxAttempts: 1);
        await postgres.ExecuteAsync($"""
            update oxbow_job set args = (select jsonb_object_agg(k, case when lower(k) = 'ending'
                    then (select jsonb_object_agg(d, case when lower(d) = 'discard' then to_jsonb('probe.retired_discard'::text) else w end) from jsonb_each(v) i(d, w))
                    else v end) from jsonb_each(args) o(k, v))
            where id = {job}
            """);
        await host.StartAsync(Ct);
        await StepHosts.EventuallyAsync(async () => await postgres.TextAsync("select state::text from oxbow_job where id = $1", job) == "discarded");

        Assert.Equal("", await EndAsync(job));
        Assert.Empty(GaveUp.Of(id));
        await host.StopAsync(Ct);
    }

    [Fact]
    public async Task A_sealed_processs_discard_is_kept_sealed_until_its_sent()
    {
        using var host = Build(seal: true);
        await host.StartAsync(Ct);
        var (tenant, ada) = NewTenant();
        var id = Guid.CreateVersion7();

        var job = await StartAsync(host, ada, id, GiveUp.Fails, maxAttempts: 1);

        Assert.Equal("discarded", await EndedAsync(job));
        Assert.Equal("true|false", await postgres.TextAsync("select sealed::text || '|' || (discard_input like '%' || $2 || '%')::text from levee_job_end where job_id = $1",
            job, tenant));
        Assert.Equal([(JobEnd.AttemptsSpent, "probe.vendor_down", 1, false)], GaveUp.Of(id));
        await host.StopAsync(Ct);
    }
}

public enum GiveUp
{
    Fails,
    Returns,
    SnoozesThenReturns,
    BillsThenFails,
}

internal static class GaveUp
{
    public static readonly ConcurrentDictionary<Guid, int> Ran = new();

    public static readonly ConcurrentDictionary<Guid, ConcurrentQueue<(JobEnd End, string Code, int Attempts, bool MayHaveReached)>> Delivered = new();

    public static IReadOnlyList<(JobEnd End, string Code, int Attempts, bool MayHaveReached)> Of(Guid id) =>
        Delivered.TryGetValue(id, out var delivered) ? [.. delivered] : [];
}

[Operation("probe.start_giving_up", "member", Effects = Effects.Write, Idempotency = Idempotency.Idempotent, Internal = true)]
public sealed record StartGivingUp(Guid Id, string Tenant, GiveUp Work, int MaxAttempts) : IOperation<long>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class StartGivingUpHandler(IJobs jobs) : IOperationHandler<StartGivingUp, long>
{
    public async Task<Result<long>> HandleAsync(StartGivingUp operation, OperationContext context, CancellationToken ct) =>
        (await jobs.StartAsync(new GivingUp(operation.Id, operation.Tenant, operation.Work), new JobOptions(MaxAttempts: operation.MaxAttempts), ct)).JobId;
}

/// <summary>A process's input that declares what its end records: the work it was for, marked given up.</summary>
public sealed record GivingUp(Guid Id, string Tenant, GiveUp Work) : IDiscardedAs<RecordGaveUp>
{
    public RecordGaveUp Discarded(JobDiscarded discarded) => new(Id, Tenant, discarded.End, discarded.ErrorCode, discarded.Attempts, discarded.MayHaveReached);
}

[Operation("probe.record_gave_up", "member", Effects = Effects.Write, Idempotency = Idempotency.Idempotent, Internal = true)]
public sealed record RecordGaveUp(Guid Id, string Tenant, JobEnd End, string Code, int Attempts, bool MayHaveReached) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class RecordGaveUpHandler : IOperationHandler<RecordGaveUp, Unit>
{
    public Task<Result<Unit>> HandleAsync(RecordGaveUp operation, OperationContext context, CancellationToken ct)
    {
        GaveUp.Delivered.GetOrAdd(operation.Id, _ => new()).Enqueue((operation.End, operation.Code, operation.Attempts, operation.MayHaveReached));
        return Task.FromResult<Result<Unit>>(Unit.Value);
    }
}

internal sealed class GivingUpProcess : IProcess<GivingUp>
{
    public async Task RunAsync(GivingUp input, ProcessContext context, CancellationToken ct)
    {
        var ran = GaveUp.Ran.AddOrUpdate(input.Id, 1, (_, n) => n + 1);
        switch (input.Work)
        {
            case GiveUp.Returns:
                return;
            case GiveUp.SnoozesThenReturns when ran == 1:
                context.Snooze(TimeSpan.FromMilliseconds(50));
                break;
            case GiveUp.SnoozesThenReturns:
                return;
            case GiveUp.BillsThenFails:
                var read = await context.SendAsync(new ReadMeter(input.Tenant, "p-1"), ct);
                Assert.True(read.IsSuccess, read.Error?.Code);
                break;
        }
        throw new InvalidOperationException("probe.vendor_down: The vendor is down.");
    }
}
