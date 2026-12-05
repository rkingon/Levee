using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Sample.Domain;

namespace Levee.IntegrationTests;

/// <summary>
/// A backfill a page at a time (<see cref="ProcessContext.EachPageAsync{TCursor, TPage}"/>): each page one step, enqueuing a
/// job per root in its own transaction, as the least-privilege role; a rerun resumes at its next page, enqueuing none twice.
/// </summary>
public sealed class BackfillTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly SystemPrincipal Platform = new("backfill");

    /// <summary>Notes in two tenants of a run of its own, by id, the order a page reads them in.</summary>
    private async Task<(string Run, List<Guid> Notes)> NotesAsync(int inA, int inB)
    {
        var run = $"b{Guid.CreateVersion7():N}";
        var notes = new List<Guid>();
        foreach (var (tenant, count) in new[] { ($"{run}a", inA), ($"{run}b", inB) })
        {
            for (var i = 0; i < count; i++)
            {
                var id = Guid.NewGuid();
                await postgres.ExecuteAsync($"insert into notes (id, tenant, text, created_at) values ('{id}', '{tenant}', 'stale', now())");
                notes.Add(id);
            }
        }
        notes.Sort((x, y) => string.CompareOrdinal(x.ToString(), y.ToString()));
        return (run, notes);
    }

    private static async Task<Result<int>> BackfillAsync(IHost host, string run, int copy = 0, int take = 2, BackfillWork work = BackfillWork.Walk)
    {
        var started = await host.Services.GetRequiredService<Dispatcher>().SendAsync(new StartNoteBackfill(run, copy, take, work), Platform, Ct);
        Assert.True(started.IsSuccess, started.Error?.Message);
        return await Backfill.For(run).Answer(copy).Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);
    }

    private Task<long> JobsAsync(string run) =>
        postgres.CountAsync($"select count(*) from oxbow_job where kind = 'levee_operation' and queue = 'recompute' and args::text like '%{run}%'");

    private async Task RecomputedAsync(string run, int notes) =>
        await StepHosts.EventuallyAsync(async () =>
            await postgres.CountAsync($"select count(*) from notes where starts_with(tenant, '{run}') and text = 'recomputed'") == notes);

    [Fact]
    public async Task A_platform_backfill_walks_its_pages_in_order_and_queues_each_root_once_in_its_own_tenant()
    {
        using var host = BackfillHosts.Build(postgres, recomputeWorkers: 4);
        await host.StartAsync(Ct);
        var (run, notes) = await NotesAsync(inA: 3, inB: 2);

        var queued = await BackfillAsync(host, run);

        Assert.Equal(5, queued.Value);
        // Two a page: from the start, past the second note, past the fourth, which read one and was done.
        Assert.Equal([Guid.Empty, notes[1], notes[3]], Backfill.For(run).Pages);
        Assert.Equal(5, await JobsAsync(run));
        // Each found in its own tenant's scope, or it would have been answered missing and nothing changed.
        await RecomputedAsync(run, 5);
        Assert.All(notes, n => Assert.Equal(1, Backfill.For(run).Recomputed.GetValueOrDefault(n)));
        await host.StopAsync(Ct);
    }

    [Fact]
    public async Task A_tenants_own_backfill_reads_and_queues_only_its_own_roots()
    {
        using var host = BackfillHosts.Build(postgres, recomputeWorkers: 4);
        await host.StartAsync(Ct);
        var (run, _) = await NotesAsync(inA: 3, inB: 2);
        var tenant = $"{run}a";

        var started = await host.Services.GetRequiredService<Dispatcher>()
            .SendAsync(new StartTenantNoteBackfill(run, tenant, 2), new Member($"ada@{tenant}", tenant), Ct);
        Assert.True(started.IsSuccess, started.Error?.Message);
        var queued = await Backfill.For(run).Answer(0).Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);

        Assert.Equal(3, queued.Value);
        await StepHosts.EventuallyAsync(async () =>
            await postgres.CountAsync($"select count(*) from notes where tenant = '{tenant}' and text = 'recomputed'") == 3);
        Assert.Equal(0, await postgres.CountAsync($"select count(*) from notes where tenant = '{run}b' and text = 'recomputed'"));
        await host.StopAsync(Ct);
    }

    [Fact]
    public async Task A_queue_with_one_worker_runs_one_recompute_at_a_time()
    {
        using var host = BackfillHosts.Build(postgres, recomputeWorkers: 1);
        await host.StartAsync(Ct);
        var (run, _) = await NotesAsync(inA: 4, inB: 4);

        var queued = await BackfillAsync(host, run, take: 3);

        Assert.Equal(8, queued.Value);
        await RecomputedAsync(run, 8);
        Assert.Equal(1, Backfill.For(run).MostAtOnce);
        await host.StopAsync(Ct);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_run_that_dies_after_a_page_committed_resumes_at_the_next_and_queues_none_twice(bool recorded)
    {
        using var host = BackfillHosts.Build(postgres, recomputeWorkers: null);
        await host.StartAsync(Ct);
        var (run, notes) = await NotesAsync(inA: 3, inB: 3);
        var backfill = Backfill.For(run);

        var started = await host.Services.GetRequiredService<Dispatcher>().SendAsync(new StartNoteBackfill(run, 0, 2, BackfillWork.DieAfterPageTwo), Platform, Ct);
        Assert.True(started.IsSuccess, started.Error?.Message);
        await backfill.Died.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        if (!recorded)
        {
            // As a run that died after the page's write committed, before its step was recorded.
            await postgres.ExecuteAsync($"""
                delete from oxbow_job_step where name = 'notes:2'
                  and job_id in (select id from oxbow_job where kind = 'levee_process' and args::text like '%{run}%')
                """);
        }
        backfill.Resume.SetResult();
        var queued = await backfill.Answer(0).Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);

        Assert.Equal(2, backfill.Runs[0]);
        Assert.Equal(6, queued.Value);
        // The second page's handler ran once: resumed past from its record, or answered what it committed.
        Assert.Equal([Guid.Empty, notes[1], notes[3], notes[5]], backfill.Pages);
        Assert.Equal(6, await JobsAsync(run));
        await host.StopAsync(Ct);
    }

    [Fact]
    public async Task A_page_that_fails_is_answered_as_its_failure_and_no_later_page_is_sent()
    {
        using var host = BackfillHosts.Build(postgres, recomputeWorkers: null);
        await host.StartAsync(Ct);
        var (run, _) = await NotesAsync(inA: 3, inB: 2);

        var queued = await BackfillAsync(host, run, work: BackfillWork.RefusePageTwo);

        Assert.Equal("probe.page_refused", queued.Error?.Code);
        Assert.Equal(2, Backfill.For(run).Pages.Count);
        // The first page's jobs stand: it committed on its own.
        Assert.Equal(2, await JobsAsync(run));
        await host.StopAsync(Ct);
    }

    [Theory]
    [InlineData(BackfillWork.Stuck, "00000000-0000-0000-0000-000000000000")]
    [InlineData(BackfillWork.StuckBytes, "YSBzZWNyZXQgY3Vyc29y")]
    public async Task A_page_that_doesnt_move_its_cursor_fails_the_run_before_its_sent_again(BackfillWork work, string cursor)
    {
        using var host = BackfillHosts.Build(postgres, recomputeWorkers: null);
        await host.StartAsync(Ct);
        var (run, _) = await NotesAsync(inA: 1, inB: 0);

        var started = await host.Services.GetRequiredService<Dispatcher>().SendAsync(new StartNoteBackfill(run, 0, 2, work), Platform, Ct);
        Assert.True(started.IsSuccess, started.Error?.Message);
        var error = "";
        await StepHosts.EventuallyAsync(async () => (error = await postgres.TextAsync($"""
            select coalesce(max(errors[array_upper(errors, 1)] ->> 'error'), '') from oxbow_job
            where kind = 'levee_process' and state = 'discarded' and args::text like '%{run}%'
            """)) != "");

        Assert.Contains("would read the same page forever", error, StringComparison.Ordinal);
        // The walk and the page, never the cursor, which may be a secret.
        Assert.Contains($"Page 1 of {(work == BackfillWork.Stuck ? "notes" : "bytes")} answered not done", error, StringComparison.Ordinal);
        Assert.DoesNotContain(cursor, error, StringComparison.Ordinal);
        Assert.DoesNotContain("a secret cursor", error, StringComparison.Ordinal);
        // Sent once: each later attempt reads the page's record, and fails on it again.
        Assert.Single(Backfill.For(run).Pages);
        await host.StopAsync(Ct);
    }

    [Fact]
    public async Task A_backfill_run_again_queues_nothing_new_while_its_jobs_wait_or_once_theyve_run()
    {
        var (run, _) = await NotesAsync(inA: 2, inB: 1);
        using (var idle = BackfillHosts.Build(postgres, recomputeWorkers: null))
        {
            await idle.StartAsync(Ct);
            Assert.Equal(3, (await BackfillAsync(idle, run, copy: 0)).Value);

            // Still queued: Unique skips each.
            Assert.Equal(0, (await BackfillAsync(idle, run, copy: 1)).Value);
            await idle.StopAsync(Ct);
        }
        Assert.Equal(3, await JobsAsync(run));

        using var host = BackfillHosts.Build(postgres, recomputeWorkers: 4);
        await host.StartAsync(Ct);
        await RecomputedAsync(run, 3);

        // Run: the page reads only what isn't recomputed, so there's nothing left to queue.
        Assert.Equal(0, (await BackfillAsync(host, run, copy: 2)).Value);
        Assert.Equal(3, await JobsAsync(run));
        await host.StopAsync(Ct);
    }
}
