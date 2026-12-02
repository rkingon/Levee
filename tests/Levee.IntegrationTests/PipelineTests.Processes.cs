using Levee.Generated;
using Levee.Oxbow;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;
using Sample.Adapters;
using Sample.Contracts;
using Sample.Domain;

namespace Levee.IntegrationTests;

public sealed partial class PipelineTests
{
    [Theory]
    [InlineData(false, 1)]
    [InlineData(true, 0)]
    public async Task A_process_is_queued_only_if_the_operation_that_starts_it_commits(bool refuse, long queued)
    {
        using var host = Build();
        var (acme, ada) = NewTenant();

        var started = await host.Services.GetRequiredService<Dispatcher>().SendAsync(new StartNoteProcess(acme, "step", refuse), ada, Ct);

        Assert.Equal(!refuse, started.IsSuccess);
        Assert.Equal(queued, await postgres.CountAsync("select count(*) from oxbow_job where kind = 'levee_process' and args::text like '%' || $1 || '%'", acme));
    }

    [Fact]
    public async Task A_process_runs_as_its_starter_in_its_scope()
    {
        using var host = Build(work: true);
        await host.StartAsync(Ct);
        var (acme, ada) = NewTenant();

        await host.Services.GetRequiredService<Dispatcher>().SendAsync(new StartNoteProcess(acme, "step", Refuse: false), ada, Ct);

        await Until(() => postgres.CountAsync("select count(*) from oxbow_job where kind = 'levee_process' and args::text like '%' || $1 || '%' and state = 'completed'", acme), 1);
        Assert.Equal(2, await postgres.CountAsync("select count(*) from notes where tenant = $1", acme));
        Assert.Equal(2, await postgres.CountAsync("select count(*) from levee_audit where scope = $1 and operation = 'notes.create' and subject = $2", acme, ada.Subject));
        await host.StopAsync(Ct);
    }

    [Theory]
    [InlineData(false, 0)]
    [InlineData(true, 1)]
    public async Task A_process_stays_in_the_scope_it_was_started_in_unless_the_platform_started_it(bool platform, long written)
    {
        using var host = Build(work: true);
        await host.StartAsync(Ct);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (acme, _) = NewTenant();
        var (globex, _) = NewTenant();
        var system = new SystemPrincipal("cron");

        // The system may act in every tenant; a process it starts from acme's operation still stays in acme.
        var started = platform
            ? await dispatcher.SendAsync(new StartPlatformProcess(globex), system, Ct)
            : await dispatcher.SendAsync(new StartStrayProcess(acme, globex), system, Ct);

        Assert.True(started.IsSuccess, started.IsSuccess ? null : started.Error.Message);
        await Until(() => postgres.CountAsync("select count(*) from oxbow_job where kind = 'levee_process' and args::text like '%' || $1 || '%' and state in ('completed', 'discarded')", globex), 1);
        Assert.Equal(written, await postgres.CountAsync("select count(*) from notes where tenant = $1", globex));
        await host.StopAsync(Ct);
    }

    [Fact]
    public async Task A_process_is_confined_by_whatever_path_its_principal_reaches_the_dispatcher()
    {
        using var host = Build(work: true);
        await host.StartAsync(Ct);
        var (acme, _) = NewTenant();
        var (globex, _) = NewTenant();

        // Its principal, handed to code holding the Dispatcher rather than sent through its context.
        Assert.True((await host.Services.GetRequiredService<Dispatcher>().SendAsync(new StartHandedProcess(acme, globex), new SystemPrincipal("cron"), Ct)).IsSuccess);

        await Until(() => postgres.CountAsync("select count(*) from oxbow_job where kind = 'levee_process' and args::text like '%' || $1 || '%' and state in ('completed', 'discarded')", globex), 1);
        Assert.Equal(0, await postgres.CountAsync("select count(*) from notes where tenant = $1", globex));
        Assert.Contains("scope.violation", await postgres.TextAsync("select errors::text from oxbow_job where args::text like '%' || $1 || '%'", globex), StringComparison.Ordinal);
        await host.StopAsync(Ct);
    }

    [Fact]
    public async Task Runs_restored_as_one_principal_object_are_each_confined_to_their_own_scope()
    {
        using var host = Build(work: true);
        await host.StartAsync(Ct);
        var (acme, _) = NewTenant();
        var (globex, _) = NewTenant();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();

        // Both restored as the same object. Acme's run is confined to acme and held; globex's then runs (confined to globex)
        // and writes; acme's, let go, tries globex.
        Assert.True((await dispatcher.SendAsync(new StartHandedProcess(acme, globex, Hold: true), new SystemPrincipal("cached"), Ct)).IsSuccess);
        await Until(() => postgres.CountAsync("select count(*) from oxbow_job where kind = 'levee_process' and args::text like '%' || $1 || '%' and state = 'running'", globex), 1);
        Assert.True((await dispatcher.SendAsync(new StartHandedProcess(globex, globex), new SystemPrincipal("cached"), Ct)).IsSuccess);
        await Until(() => postgres.CountAsync("select count(*) from notes where tenant = $1", globex), 1);
        HandedProcess.Gates.GetOrAdd(globex, _ => new(TaskCreationOptions.RunContinuationsAsynchronously)).TrySetResult();

        await Until(() => postgres.CountAsync("select count(*) from oxbow_job where kind = 'levee_process' and args::text like '%' || $1 || '%' and state in ('completed', 'discarded')", globex), 2);
        Assert.Equal(1, await postgres.CountAsync("select count(*) from notes where tenant = $1", globex));
        await host.StopAsync(Ct);
    }

    [Fact]
    public async Task A_process_that_snoozes_before_its_first_await_runs_again()
    {
        using var host = Build(work: true);
        await host.StartAsync(Ct);
        var (acme, ada) = NewTenant();

        await host.Services.GetRequiredService<Dispatcher>().SendAsync(new StartEagerSnooze(acme), ada, Ct);

        await Until(() => postgres.CountAsync("select count(*) from notes where tenant = $1", acme), 1);
        Assert.Equal(1, await postgres.CountAsync("select count(*) from notes where tenant = $1 and text = 'after snooze'", acme));
        await host.StopAsync(Ct);
    }

    private static async Task Until(Func<Task<long>> count, long expected)
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);
        long seen;
        while ((seen = await count()) < expected)
        {
            Assert.True(DateTime.UtcNow < deadline, $"Waited 30s for {expected}, saw {seen}.");
            await Task.Delay(100, Ct);
        }
    }

    private sealed class CachedIdentity(Principal principal) : IJobPrincipals
    {
        public ValueTask<Principal> RestoreAsync(JobPrincipal job, CancellationToken ct) => ValueTask.FromResult(principal);
    }

    [Fact]
    public async Task A_completed_tenant_process_leaves_its_hosts_service_identity_usable()
    {
        await using var pool = NpgsqlDataSource.Create(postgres.App);
        var identity = new SystemPrincipal("review-cron");
        using var host = BuildOnPool(pool, new CachedIdentity(identity));
        await host.StartAsync(Ct);
        try
        {
            var dispatcher = host.Services.GetRequiredService<Dispatcher>();
            Assert.True((await dispatcher.SendAsync(new ReviewPing(), identity, Ct)).IsSuccess);
            var start = await dispatcher.SendAsync(new StartNoteProcess("review-tenant", "review", false), identity, Ct);
            Assert.True(start.IsSuccess, start.Error?.Message);
            using var timer = CancellationTokenSource.CreateLinkedTokenSource(Ct);
            timer.CancelAfter(TimeSpan.FromSeconds(15));
            // The queue is the jobs role's to read: the app's sees only what its own transaction enqueued.
            await using var queue = NpgsqlDataSource.Create(postgres.Jobs);
            await using var job = queue.CreateCommand("select state::text from oxbow_job where kind = 'levee_process' and args->>'scope' = 'review-tenant'");
            while (!Equals(await job.ExecuteScalarAsync(timer.Token), "completed"))
            {
                await Task.Delay(50, timer.Token);
            }
            var after = await dispatcher.SendAsync(new ReviewPing(), identity, Ct);
            Assert.True(after.IsSuccess, after.Error?.Code + " " + after.Error?.Message);
        }
        finally
        {
            await host.StopAsync(Ct);
        }
    }

    [Fact]
    public async Task Overlapping_runs_with_one_restored_identity_complete_in_their_own_scopes()
    {
        using var timer = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        timer.CancelAfter(TimeSpan.FromSeconds(20));
        var ct = timer.Token;
        var first = $"first-{Guid.NewGuid():N}";
        var second = $"second-{Guid.NewGuid():N}";
        var identity = new SystemPrincipal("review-shared");
        await using var pool = NpgsqlDataSource.Create(postgres.App);
        using var host = BuildOnPool(pool, new CachedIdentity(identity));
        await host.StartAsync(ct);
        try
        {
            var dispatcher = host.Services.GetRequiredService<Dispatcher>();
            Assert.True((await dispatcher.SendAsync(new StartHandedProcess(first, first, Hold: true), identity, ct)).IsSuccess);
            // The gate is installed inside RunAsync, after restoration and confinement.
            while (!HandedProcess.Gates.ContainsKey(first))
            {
                await Task.Delay(25, ct);
            }
            Assert.True((await dispatcher.SendAsync(new StartHandedProcess(second, second), identity, ct)).IsSuccess);
            // The queue is the jobs role's to read: the app's sees only what its own transaction enqueued.
            await using var queue = NpgsqlDataSource.Create(postgres.Jobs);
            await using var job = queue.CreateCommand("select state::text from oxbow_job where kind = 'levee_process' and args->>'scope' = $1");
            var tenant = job.Parameters.AddWithValue(second);
            foreach (var scope in new[] { second, first })
            {
                if (scope == first)
                {
                    HandedProcess.Gates[first].TrySetResult();
                }
                tenant.Value = scope;
                string? state;
                while ((state = await job.ExecuteScalarAsync(ct) as string) is not ("discarded" or "completed" or "cancelled"))
                {
                    await Task.Delay(25, ct);
                }
                Assert.Equal("completed", state);
                Assert.Equal(1, await postgres.CountAsync("select count(*) from notes where tenant = $1 and text = 'handed'", scope));
            }
        }
        finally
        {
            HandedProcess.Gates.GetOrAdd(first, _ => new(TaskCreationOptions.RunContinuationsAsynchronously)).TrySetResult();
            await host.StopAsync(Ct);
            HandedProcess.Gates.TryRemove(first, out _);
        }
    }
}
