using Levee.EntityFrameworkCore;
using Levee.Events;
using Levee.Generated;
using Levee.Oxbow;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Npgsql;
using Oxbow;
using Sample.Adapters;
using Sample.Contracts;

namespace Levee.IntegrationTests;

/// <summary>
/// A drain woken as what it may take commits: its run starts at once, one at a time, coalesced, never for a rolled-back write,
/// and its schedule still the backstop; off, nothing marks, sends or listens.
/// </summary>
public sealed class WakeOnCommitTests(OwnPostgresFixture postgres) : IClassFixture<OwnPostgresFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>
    /// A Host working a queue of the test's own, so no other test's insert spends Oxbow's wake on it, polling too seldom to
    /// deliver anything a wake didn't, and scheduling the drain too seldom for its schedule to.
    /// </summary>
    private IHost Build(string name, IEventDrain drain, string queue, Action<DrainOptions>? more = null, Action<OxbowOptions>? oxbow = null,
        Func<IServiceProvider, NpgsqlDataSource>? jobs = null, Action<IServiceCollection>? services = null)
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration["Sample:BannedWords"] = "list";
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(postgres.App));
        builder.Services.AddDbContext<SampleDbContext>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));
        builder.Services.AddLeveeOperations(builder.Configuration, o => o.Events(e => e.Drain(name, EventsFrom.Now, _ => drain, d =>
        {
            d.ConnectionString = postgres.Drain;
            d.Queue = queue;
            d.WakeOnCommit = true;
            d.Interval = TimeSpan.FromHours(1);
            more?.Invoke(d);
        })));
        builder.Services.AddLeveePostgres<SampleDbContext>();
        builder.Services.AddLeveeOxbow(jobs ?? postgres.JobsSource, o =>
        {
            o.Queues[queue] = new QueueOptions { MaxWorkers = 4 };
            // Levee's upkeep goes on the first queue by name: never the test's, whose wakes it would share Oxbow's limiter with.
            o.Queues["aupkeep"] = new QueueOptions { MaxWorkers = 1 };
            o.FetchPollInterval = TimeSpan.FromSeconds(30);
            oxbow?.Invoke(o);
        }).AddLeveeJobs();
        builder.Services.AddSingleton<IAccessPolicy, TenantAccess>();
        services?.Invoke(builder.Services);
        return builder.Build();
    }

    private static string Name() => $"d{Guid.CreateVersion7():N}";

    private static string Queue() => $"q{Guid.CreateVersion7():N}"[..30];

    private static (string Tenant, Member Member) NewTenant()
    {
        var tenant = $"t{Guid.CreateVersion7():N}";
        return (tenant, new Member($"ada@{tenant}", tenant));
    }

    private static async Task<NoteView> CreateAsync(IHost host, string tenant, Member member, string text) =>
        (await host.Services.GetRequiredService<Dispatcher>().SendAsync(new CreateNote(Guid.CreateVersion7(), tenant, text), member, Ct)).Value;

    private static string? Text(ProductEvent e) => e.Kind == "operation" && e.Input is { } input && input.TryGetProperty("text", out var text) ? text.GetString() : null;

    private static async Task UntilAsync(Func<Task<bool>> done, TimeSpan within, string what)
    {
        var deadline = DateTime.UtcNow + within;
        while (!await done())
        {
            Assert.True(DateTime.UtcNow < deadline, what);
            await Task.Delay(20, Ct);
        }
    }

    private static Task UntilAsync(Func<bool> done, TimeSpan within, string what) => UntilAsync(() => Task.FromResult(done()), within, what);

    private Task<long> JobsAsync(string drain, string? states = null) => postgres.CountAsync(
        $"select count(*) from oxbow_job where kind = 'levee_events' and args ->> 'drain' = $1{(states is null ? "" : $" and state::text = any(string_to_array('{states}', ','))")}", drain);

    private const string Live = "available,pending,running,scheduled,retryable";

    /// <summary>Started, listening, its first scheduled run and the start's wake ended: nothing of the drain's is queued or running.</summary>
    private async Task QuietAsync(IHost host, string drain)
    {
        await UntilAsync(() => host.Services.GetRequiredService<DrainWakeListener>().Connects > 0, TimeSpan.FromSeconds(10), "The listener never listened.");
        await UntilAsync(async () => await postgres.CountAsync("select count(*) from oxbow_periodic_job where name = $1 and last_run_at is not null",
            $"levee-events:{drain}") > 0, TimeSpan.FromSeconds(20), "The schedule never ran the drain.");
        await UntilAsync(async () => await JobsAsync(drain, Live) == 0, TimeSpan.FromSeconds(10), "The drain's start runs never ended.");
    }

    /// <summary>
    /// Nothing but the wake could deliver it in time: the drain is scheduled hourly and Oxbow polls every 30 seconds. How long
    /// it took is written out, never asserted, so a loaded machine can't fail it.
    /// </summary>
    [Fact]
    public async Task A_matching_commit_is_delivered_within_moments_of_its_commit_not_at_the_drains_next_interval()
    {
        var (name, queue) = (Name(), Queue());
        var delivered = new System.Collections.Concurrent.ConcurrentDictionary<string, DateTimeOffset>();
        var drain = new RecordingDrain
        {
            Before = (batch, _) =>
            {
                foreach (var each in batch.Events)
                {
                    delivered.TryAdd(Text(each) ?? "", DateTimeOffset.UtcNow);
                }
                return Task.CompletedTask;
            },
        };
        using var host = Build(name, drain, queue);
        await host.StartAsync(Ct);
        try
        {
            await QuietAsync(host, name);
            var (tenant, ada) = NewTenant();
            var took = new List<TimeSpan>();
            for (var i = 0; i < 5; i++)
            {
                // Apart, so Oxbow 1.2.1's one wake per queue per 100 ms never takes this one.
                await Task.Delay(300, Ct);
                var text = $"prompt {i}";
                await CreateAsync(host, tenant, ada, text);
                var committed = DateTimeOffset.UtcNow;
                await UntilAsync(() => drain.Events.Any(e => Text(e) == text), TimeSpan.FromSeconds(10), $"{text} was never delivered.");
                took.Add(delivered[text] - committed);
            }

            TestContext.Current.TestOutputHelper?.WriteLine($"commit to delivery: {string.Join(", ", took.Select(t => $"{t.TotalMilliseconds:F0} ms"))}");
        }
        finally
        {
            await host.StopAsync(Ct);
        }
    }

    [Fact]
    public async Task Wakes_from_two_hosts_at_once_never_run_one_drain_twice_at_the_same_time()
    {
        var (name, queue) = (Name(), Queue());
        var (running, most) = (0, 0);
        var drain = new RecordingDrain
        {
            Before = async (_, ct) =>
            {
                var now = Interlocked.Increment(ref running);
                InterlockedMax(ref most, now);
                await Task.Delay(20, ct);
                Interlocked.Decrement(ref running);
            },
        };
        using var one = Build(name, drain, queue);
        using var two = Build(name, drain, queue);
        await one.StartAsync(Ct);
        await two.StartAsync(Ct);
        try
        {
            await QuietAsync(one, name);
            await QuietAsync(two, name);
            var (tenant, ada) = NewTenant();

            await Task.WhenAll(Enumerable.Range(0, 30).Select(i => CreateAsync(i % 2 == 0 ? one : two, tenant, ada, $"at once {i}")));
            await UntilAsync(() => drain.Events.Count(e => Text(e)?.StartsWith("at once", StringComparison.Ordinal) == true) >= 30,
                TimeSpan.FromSeconds(10), "Not every commit was delivered.");

            Assert.Equal(1, most);
            Assert.Equal(30, drain.Events.Where(e => Text(e)?.StartsWith("at once", StringComparison.Ordinal) == true).Select(Text).Distinct().Count());
        }
        finally
        {
            await one.StopAsync(Ct);
            await two.StopAsync(Ct);
        }

        static void InterlockedMax(ref int target, int value)
        {
            for (var seen = Volatile.Read(ref target); value > seen; seen = Volatile.Read(ref target))
            {
                if (Interlocked.CompareExchange(ref target, value, seen) == seen)
                {
                    return;
                }
            }
        }
    }

    /// <summary>
    /// A run X held as it delivers, a burst behind it, and the follow-up Y held as it delivers that burst. Every commit of the
    /// burst preceded Y, so Y covers them all: a resolution that started after X ended and met Y running would enqueue a third.
    /// </summary>
    [Fact]
    public async Task A_burst_behind_a_running_run_costs_one_run_after_it_and_what_committed_meanwhile_is_delivered_by_it()
    {
        var (name, queue) = (Name(), Queue());
        var (first, firstGo) = (new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously), new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
        var (burst, burstGo) = (new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously), new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
        var drain = new RecordingDrain();
        using var host = Build(name, drain, queue);
        await host.StartAsync(Ct);
        try
        {
            await QuietAsync(host, name);
            var (tenant, ada) = NewTenant();
            var released = false;
            host.Services.GetRequiredService<DrainWakeListener>().Resolving = (_, ct) => Volatile.Read(ref released) ? burst.Task.WaitAsync(ct) : Task.CompletedTask;
            drain.Before = async (batch, ct) =>
            {
                if (batch.Events.Any(e => Text(e) == "first"))
                {
                    first.TrySetResult();
                    await firstGo.Task.WaitAsync(ct);
                }
                else if (batch.Events.Any(e => Text(e)?.StartsWith("burst", StringComparison.Ordinal) == true))
                {
                    burst.TrySetResult();
                    await burstGo.Task.WaitAsync(ct);
                }
            };
            var before = await JobsAsync(name);
            await CreateAsync(host, tenant, ada, "first");
            await first.Task.WaitAsync(TimeSpan.FromSeconds(5), Ct);

            // Committed while the run's pass, opened before them, delivers: none is its to read.
            for (var i = 0; i < 20; i++)
            {
                await CreateAsync(host, tenant, ada, $"burst {i}");
            }
            await Task.Delay(500, Ct);
            Assert.Equal(1, await JobsAsync(name, Live));
            Volatile.Write(ref released, true);
            firstGo.SetResult();
            await burst.Task.WaitAsync(TimeSpan.FromSeconds(5), Ct);
            await Task.Delay(500, Ct);
            burstGo.SetResult();

            await UntilAsync(() => drain.Events.Count(e => Text(e)?.StartsWith("burst", StringComparison.Ordinal) == true) == 20, TimeSpan.FromSeconds(5),
                "What committed during the run was never delivered.");
            await UntilAsync(async () => await JobsAsync(name, Live) == 0, TimeSpan.FromSeconds(5), "The runs never ended.");
            await Task.Delay(500, Ct);
            Assert.Equal(2, await JobsAsync(name) - before);
        }
        finally
        {
            firstGo.TrySetResult();
            burstGo.TrySetResult();
            await host.StopAsync(Ct);
        }
    }

    /// <summary>
    /// A resolver waiting for its drain's turn while another enqueued the follow-up, here the test, holding the turn as it does:
    /// it reads that job once its turn comes, and enqueues no other. Read in the statement that waited, it wouldn't see it.
    /// </summary>
    [Fact]
    public async Task A_resolver_that_waited_its_turn_sees_the_job_enqueued_meanwhile_and_enqueues_no_other()
    {
        var (name, queue) = (Name(), Queue());
        var (first, firstGo) = (new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously), new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
        var (during, duringGo) = (new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously), new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
        var drain = new RecordingDrain();
        using var host = Build(name, drain, queue);
        await host.StartAsync(Ct);
        try
        {
            await QuietAsync(host, name);
            var (tenant, ada) = NewTenant();
            drain.Before = async (batch, ct) =>
            {
                if (batch.Events.Any(e => Text(e) == "first"))
                {
                    first.TrySetResult();
                    await firstGo.Task.WaitAsync(ct);
                }
                else if (batch.Events.Any(e => Text(e) == "during"))
                {
                    during.TrySetResult();
                    await duringGo.Task.WaitAsync(ct);
                }
            };
            var before = await JobsAsync(name);
            await CreateAsync(host, tenant, ada, "first");
            await first.Task.WaitAsync(TimeSpan.FromSeconds(5), Ct);
            var running = await postgres.TextAsync("select id::text || ':' || xmin::text from oxbow_job where args ->> 'drain' = $1 and state = 'running'", name);
            await CreateAsync(host, tenant, ada, "during");
            // The wake met X running: its insert's conflict wrote X's row.
            await UntilAsync(async () => await postgres.TextAsync("select id::text || ':' || xmin::text from oxbow_job where id = $1",
                long.Parse(running.Split(':')[0], System.Globalization.CultureInfo.InvariantCulture)) != running, TimeSpan.FromSeconds(5), "The wake never met the running run.");

            await using var turn = new NpgsqlConnection(postgres.Owner);
            await turn.OpenAsync(Ct);
            await using (var take = new NpgsqlCommand("select pg_advisory_lock(hashtextextended($1, 0))", turn))
            {
                take.Parameters.AddWithValue($"levee_drain_wake:public.{name}");
                await take.ExecuteNonQueryAsync(Ct);
            }
            firstGo.SetResult();
            await UntilAsync(async () => await postgres.CountAsync("select count(*) from pg_locks where locktype = 'advisory' and not granted") > 0,
                TimeSpan.FromSeconds(5), "The resolver never waited for its turn.");
            var jobs = host.Services.GetRequiredKeyedService<NpgsqlDataSource>(LeveeOxbow.JobsDataSource);
            await using (var connection = await jobs.OpenConnectionAsync(Ct))
            {
                await host.Services.GetRequiredService<IOxbowNpgsqlClient>().InsertAsync(connection, null, new DrainEvents(name),
                    DrainWake.Schedule(new DrainOptions { Queue = queue }, woken: true), Ct);
            }
            await during.Task.WaitAsync(TimeSpan.FromSeconds(5), Ct);
            await using (var give = new NpgsqlCommand("select pg_advisory_unlock_all()", turn))
            {
                await give.ExecuteNonQueryAsync(Ct);
            }
            await Task.Delay(500, Ct);
            duringGo.SetResult();

            await UntilAsync(async () => await JobsAsync(name, Live) == 0, TimeSpan.FromSeconds(5), "The runs never ended.");
            await Task.Delay(500, Ct);
            Assert.Equal(2, await JobsAsync(name) - before);
        }
        finally
        {
            firstGo.TrySetResult();
            duringGo.TrySetResult();
            await host.StopAsync(Ct);
        }
    }

    [Fact]
    public async Task A_rolled_back_write_wakes_nothing_and_a_drain_filtering_another_type_isnt_woken()
    {
        var (drain, name, queue) = (new RecordingDrain(), Name(), Queue());
        var asked = 0;
        using var host = Build(name, drain, queue, d => d.Filter.On<EditNote>().Where(_ =>
        {
            Interlocked.Increment(ref asked);
            return true;
        }));
        await host.StartAsync(Ct);
        try
        {
            await QuietAsync(host, name);
            var wakes = host.Services.GetRequiredService<DrainWakes>();
            var sent = wakes.Sent(name);
            var (tenant, ada) = NewTenant();
            var dispatcher = host.Services.GetRequiredService<Dispatcher>();

            var note = await CreateAsync(host, tenant, ada, "not edited");
            var again = await dispatcher.SendAsync(new CreateNote(note.Id, tenant, "refused"), ada, Ct);
            Assert.False(again.IsSuccess);
            await Task.Delay(500, Ct);
            Assert.Equal(sent, wakes.Sent(name));
            Assert.Equal(0, Volatile.Read(ref asked));

            await dispatcher.SendAsync(new EditNote(note.Id, tenant, "edited", note.Version), ada, Ct);
            await UntilAsync(() => drain.Events.Any(e => e.Is<EditNote>() && e.Scope == tenant), TimeSpan.FromSeconds(5), "The edit was never delivered.");
            // Counted once Postgres answered the NOTIFY, which a busy machine may run after the delivery it started.
            await UntilAsync(() => wakes.Sent(name) == sent + 1, TimeSpan.FromSeconds(5), "The edit's wake was never counted.");
        }
        finally
        {
            await host.StopAsync(Ct);
        }
    }

    private static readonly AsyncLocal<bool> Sending = new();

    [Fact]
    public async Task A_where_isnt_asked_as_the_write_commits_so_it_wakes_the_drain_and_decides_only_what_is_delivered()
    {
        var (drain, name, queue) = (new RecordingDrain(), Name(), Queue());
        var asked = new List<bool>();
        using var host = Build(name, drain, queue, d => d.Filter.Committed().Where(_ =>
        {
            lock (asked)
            {
                asked.Add(Sending.Value);
            }
            return false;
        }));
        await host.StartAsync(Ct);
        try
        {
            await QuietAsync(host, name);
            var wakes = host.Services.GetRequiredService<DrainWakes>();
            var sent = wakes.Sent(name);
            var (tenant, ada) = NewTenant();

            Sending.Value = true;
            await CreateAsync(host, tenant, ada, "left out");
            Sending.Value = false;
            await UntilAsync(() => wakes.Sent(name) > sent, TimeSpan.FromSeconds(5), "The drain was never woken.");
            await UntilAsync(() =>
            {
                lock (asked)
                {
                    return asked.Count > 0;
                }
            }, TimeSpan.FromSeconds(5), "The woken run never read the write.");

            lock (asked)
            {
                Assert.DoesNotContain(true, asked);
            }
            Assert.DoesNotContain(drain.Events, e => e.Scope == tenant);
        }
        finally
        {
            await host.StopAsync(Ct);
        }
    }

    [Fact]
    public async Task A_process_that_only_polls_listens_for_nothing_and_its_schedule_delivers()
    {
        var (drain, name, queue) = (new RecordingDrain(), Name(), Queue());
        using var host = Build(name, drain, queue, d => d.Interval = TimeSpan.FromSeconds(2), o =>
        {
            o.PollOnly = true;
            o.FetchPollInterval = TimeSpan.FromMilliseconds(200);
        });
        await host.StartAsync(Ct);
        try
        {
            var (tenant, ada) = NewTenant();
            await CreateAsync(host, tenant, ada, "scheduled");

            await UntilAsync(() => drain.Events.Any(e => Text(e) == "scheduled"), TimeSpan.FromSeconds(10), "The schedule never delivered it.");
            Assert.Equal(0, host.Services.GetRequiredService<DrainWakeListener>().Connects);
            Assert.Equal(0, await postgres.CountAsync("select count(*) from pg_stat_activity where query = 'listen levee_drain_wake'"));
        }
        finally
        {
            await host.StopAsync(Ct);
        }
    }

    [Fact]
    public async Task Off_nothing_marks_sends_or_listens_and_the_scheduled_job_is_as_it_was()
    {
        var (drain, name, queue) = (new RecordingDrain(), Name(), Queue());
        using var host = Build(name, drain, queue, d => d.WakeOnCommit = false);
        await host.StartAsync(Ct);
        try
        {
            Assert.Null(host.Services.GetService<IAuditCommitted>());
            Assert.Null(host.Services.GetService<DrainWakes>());
            Assert.Null(host.Services.GetService<DrainWakeListener>());
            await UntilAsync(async () => await JobsAsync(name) > 0, TimeSpan.FromSeconds(20), "The schedule never ran the drain.");

            Assert.Equal(await JobsAsync(name), await postgres.CountAsync("select count(*) from oxbow_job where args = jsonb_build_object('drain', $1::text)", name));
            Assert.Equal(0, await postgres.CountAsync("select count(*) from oxbow_job where args ->> 'drain' = $1 and metadata ? 'levee:wake'", name));
            Assert.Equal(0, await postgres.CountAsync("select count(*) from pg_stat_activity where query = 'listen levee_drain_wake'"));
        }
        finally
        {
            await host.StopAsync(Ct);
        }
    }

    [Fact]
    public async Task The_smallest_jobs_pool_the_start_allows_still_works_the_queue_and_one_smaller_is_refused()
    {
        var (drain, name, queue) = (new RecordingDrain(), Name(), Queue());
        using var three = Build(name, drain, queue, jobs: _ => NpgsqlDataSource.Create(new NpgsqlConnectionStringBuilder(postgres.Jobs) { MaxPoolSize = 3 }.ConnectionString));
        await three.StartAsync(Ct);
        try
        {
            await QuietAsync(three, name);
            var (tenant, ada) = NewTenant();
            await CreateAsync(three, tenant, ada, "three");
            await UntilAsync(() => drain.Events.Any(e => Text(e) == "three"), TimeSpan.FromSeconds(5), "A pool of three never delivered it.");
        }
        finally
        {
            await three.StopAsync(Ct);
        }

        using var two = Build(Name(), new RecordingDrain(), Queue(),
            jobs: _ => NpgsqlDataSource.Create(new NpgsqlConnectionStringBuilder(postgres.Jobs) { MaxPoolSize = 2 }.ConnectionString));
        var refused = await Assert.ThrowsAnyAsync<Exception>(() => two.StartAsync(Ct));
        Assert.Contains("pools 2 connections", refused.Message, StringComparison.Ordinal);
        Assert.Contains("Fix:", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_wake_for_a_drain_whose_periodic_job_is_paused_enqueues_nothing_and_a_paused_queue_holds_a_woken_run()
    {
        var (drain, name, queue) = (new RecordingDrain(), Name(), Queue());
        using var host = Build(name, drain, queue);
        await host.StartAsync(Ct);
        try
        {
            await QuietAsync(host, name);
            var client = host.Services.GetRequiredService<IOxbowNpgsqlClient>();
            var (tenant, ada) = NewTenant();
            var before = await JobsAsync(name);

            await client.PausePeriodicJobAsync($"levee-events:{name}", Ct);
            await CreateAsync(host, tenant, ada, "paused schedule");
            await Task.Delay(500, Ct);
            Assert.Equal(before, await JobsAsync(name));

            await client.ResumePeriodicJobAsync($"levee-events:{name}", Ct);
            await UntilAsync(async () => await JobsAsync(name, Live) == 0, TimeSpan.FromSeconds(5), "The resumed schedule's run never ended.");
            await client.PauseQueueAsync(queue, Ct);
            await CreateAsync(host, tenant, ada, "paused queue");
            await UntilAsync(async () => await JobsAsync(name, "available") == 1, TimeSpan.FromSeconds(5), "The wake enqueued nothing.");
            await Task.Delay(300, Ct);
            Assert.DoesNotContain(drain.Events, e => Text(e) == "paused queue");

            await client.ResumeQueueAsync(queue, Ct);
            await UntilAsync(() => drain.Events.Any(e => Text(e) == "paused queue"), TimeSpan.FromSeconds(35), "The queue's resume never ran it.");
        }
        finally
        {
            await host.StopAsync(Ct);
        }
    }

    /// <summary>
    /// A woken run left waiting with its own wake spent, as a fetch that ran while a duplicate insert held its row leaves it: the
    /// next wake meets it as the duplicate, and its run starts within moments of that commit, the queue polled every 2 minutes.
    /// </summary>
    [Fact]
    public async Task A_wake_that_meets_its_drains_run_waiting_unfetched_starts_it_within_moments()
    {
        var (drain, name, queue) = (new RecordingDrain(), Name(), Queue());
        using var host = Build(name, drain, queue, oxbow: o => o.FetchPollInterval = TimeSpan.FromMinutes(2));
        await host.StartAsync(Ct);
        try
        {
            await QuietAsync(host, name);
            var client = host.Services.GetRequiredService<IOxbowNpgsqlClient>();
            var (tenant, ada) = NewTenant();
            // A fetch late enough to come after the hold takes the job, and leaves nothing to meet: set up again then.
            var waiting = "";
            for (var attempt = 1; ; attempt++)
            {
                waiting = $"waiting {attempt}";
                await client.PauseQueueAsync(queue, Ct);
                await CreateAsync(host, tenant, ada, waiting);
                await UntilAsync(async () => await JobsAsync(name, "available") == 1, TimeSpan.FromSeconds(5), "The wake enqueued nothing.");
                await using (var holding = new NpgsqlConnection(postgres.Owner))
                {
                    await holding.OpenAsync(Ct);
                    await using var held = await holding.BeginTransactionAsync(Ct);
                    await using (var hold = new NpgsqlCommand(
                        "select id from oxbow_job where kind = 'levee_events' and args ->> 'drain' = $1 and state = 'available' for update", holding, held))
                    {
                        hold.Parameters.AddWithValue(name);
                        Assert.NotNull(await hold.ExecuteScalarAsync(Ct));
                    }
                    // Whatever fetch the resume prompts passes the held row by.
                    await client.ResumeQueueAsync(queue, Ct);
                    await Task.Delay(1000, Ct);
                    await held.CommitAsync(Ct);
                }
                await Task.Delay(500, Ct);
                if (await JobsAsync(name, "available") == 1 && !drain.Events.Any(e => Text(e) == waiting))
                {
                    break;
                }
                Assert.True(attempt < 5, "A fetch took the held run each time, so no wake met one waiting.");
                await UntilAsync(() => drain.Events.Any(e => Text(e) == waiting), TimeSpan.FromSeconds(20), "The run fetched early delivered nothing.");
                await QuietAsync(host, name);
            }

            await CreateAsync(host, tenant, ada, "meets it");
            var committed = DateTimeOffset.UtcNow;
            await UntilAsync(() => drain.Events.Any(e => Text(e) == "meets it"), TimeSpan.FromSeconds(20), "The run met as a duplicate never started.");

            Assert.Contains(drain.Events, e => Text(e) == waiting);
            TestContext.Current.TestOutputHelper?.WriteLine($"commit to delivery: {(DateTimeOffset.UtcNow - committed).TotalMilliseconds:F0} ms");
        }
        finally
        {
            await host.StopAsync(Ct);
        }
    }

    [Fact]
    public async Task A_woken_run_that_finds_the_drain_held_runs_once_its_holder_lets_go_with_no_further_commit()
    {
        var (name, queue) = (Name(), Queue());
        var delivering = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var drain = new RecordingDrain();
        using var host = Build(name, drain, queue);
        await host.StartAsync(Ct);
        try
        {
            await QuietAsync(host, name);
            var (tenant, ada) = NewTenant();
            await host.Services.GetRequiredService<IOxbowNpgsqlClient>().PausePeriodicJobAsync($"levee-events:{name}", Ct);
            await CreateAsync(host, tenant, ada, "held");
            drain.Before = async (batch, ct) =>
            {
                if (batch.Events.Any(e => Text(e) == "held"))
                {
                    delivering.TrySetResult();
                    await release.Task.WaitAsync(ct);
                }
            };
            // A run of no job's: a rescue's, or the owner's by hand, holding the drain from before what commits next.
            var holder = host.Services.GetRequiredService<DrainEventsWorker>().RunAsync(name, Ct);
            await delivering.Task.WaitAsync(TimeSpan.FromSeconds(5), Ct);
            await host.Services.GetRequiredService<IOxbowNpgsqlClient>().ResumePeriodicJobAsync($"levee-events:{name}", Ct);
            await CreateAsync(host, tenant, ada, "after the holder's pass");
            await UntilAsync(async () => await JobsAsync(name, "running") == 1, TimeSpan.FromSeconds(5), "The wake never ran the drain.");
            await Task.Delay(600, Ct);

            Assert.Equal(1, await JobsAsync(name, Live));
            release.SetResult();
            await holder;
            await UntilAsync(() => drain.Events.Any(e => Text(e) == "after the holder's pass"), TimeSpan.FromSeconds(3),
                "What committed after the holder's pass was never delivered.");
        }
        finally
        {
            release.TrySetResult();
            await host.StopAsync(Ct);
        }
    }

    [Fact]
    public async Task A_run_that_stops_at_its_time_wakes_the_drain_again_and_a_resumed_pass_goes_on_to_what_committed_since()
    {
        var (drain, name, queue) = (new RecordingDrain(), Name(), Queue());
        using var host = Build(name, drain, queue, d =>
        {
            d.BatchSize = 2;
            d.RunFor = TimeSpan.Zero;
        });
        await host.StartAsync(Ct);
        try
        {
            await QuietAsync(host, name);
            var (tenant, ada) = NewTenant();

            // A batch a run, each run stopping at its time with more to read: the wake it leaves runs the next.
            await Task.WhenAll(Enumerable.Range(0, 7).Select(i => CreateAsync(host, tenant, ada, $"stepped {i}")));
            await UntilAsync(() => drain.Events.Count(e => Text(e)?.StartsWith("stepped", StringComparison.Ordinal) == true) == 7, TimeSpan.FromSeconds(10),
                "A run that stopped at its time left what it hadn't read.");
        }
        finally
        {
            await host.StopAsync(Ct);
        }

        // By hand, where nothing listens: a pass left open at RunFor is finished, then a fresh one reads what committed since.
        using var stopping = Build(name, drain, queue, d =>
        {
            d.BatchSize = 2;
            d.RunFor = TimeSpan.Zero;
        }, o => o.Queues.Clear());
        var (other, bea) = NewTenant();
        for (var i = 0; i < 3; i++)
        {
            await CreateAsync(stopping, other, bea, $"open {i}");
        }
        await stopping.Services.GetRequiredService<DrainEventsWorker>().RunAsync(name, Ct);
        Assert.DoesNotContain(drain.Events, e => Text(e) == "open 2");
        await CreateAsync(stopping, other, bea, "since");

        using var resuming = Build(name, drain, queue, d => d.BatchSize = 2, o => o.Queues.Clear());
        await resuming.Services.GetRequiredService<DrainEventsWorker>().RunAsync(name, Ct);
        Assert.Contains(drain.Events, e => Text(e) == "open 2");
        Assert.Contains(drain.Events, e => Text(e) == "since");
    }

    private sealed class Later : IRetryPolicy
    {
        public DateTimeOffset NextRetry(JobRow job) => DateTimeOffset.UtcNow.AddMinutes(1);
    }

    [Fact]
    public async Task A_failing_batch_keeps_oxbows_backoff_however_many_commits_wake_it()
    {
        var (name, queue) = (Name(), Queue());
        var failing = 0;
        var drain = new RecordingDrain();
        using var host = Build(name, drain, queue, services: s => s.Replace(ServiceDescriptor.Singleton<IRetryPolicy>(new Later())));
        await host.StartAsync(Ct);
        try
        {
            await QuietAsync(host, name);
            drain.Before = (_, _) =>
            {
                Interlocked.Increment(ref failing);
                throw new TimeoutException("the receiver is down");
            };
            var (tenant, ada) = NewTenant();
            await CreateAsync(host, tenant, ada, "failing");
            await UntilAsync(async () => await JobsAsync(name, "retryable") == 1, TimeSpan.FromSeconds(5), "The failing run never failed.");
            var tried = Volatile.Read(ref failing);

            for (var i = 0; i < 10; i++)
            {
                await CreateAsync(host, tenant, ada, $"more {i}");
                await Task.Delay(100, Ct);
            }

            Assert.Equal(tried, Volatile.Read(ref failing));
            Assert.Equal(1, await JobsAsync(name, "retryable"));
            Assert.Equal(1, await JobsAsync(name, Live));
        }
        finally
        {
            await host.StopAsync(Ct);
        }
    }

    [Fact]
    public async Task A_replay_asked_while_commits_never_stop_is_delivered_and_one_that_fails_is_sent_again_once_an_interval()
    {
        var (name, queue) = (Name(), Queue());
        var replays = 0;
        var refusing = true;
        var drain = new RecordingDrain();
        using var host = Build(name, drain, queue, d => d.Interval = TimeSpan.FromSeconds(1));
        await host.StartAsync(Ct);
        try
        {
            await QuietAsync(host, name);
            var (tenant, ada) = NewTenant();
            drain.Before = (batch, _) =>
            {
                if (batch.Replay)
                {
                    Interlocked.Increment(ref replays);
                    if (Volatile.Read(ref refusing))
                    {
                        throw new TimeoutException("the receiver is down for replays");
                    }
                }
                else if (batch.Events.Any(e => Text(e) == "rejected"))
                {
                    throw new ProductEventsRejectedException([.. batch.Events.Where(e => Text(e) == "rejected").Select(e => e.EventId)], "refused");
                }
                return Task.CompletedTask;
            };
            await CreateAsync(host, tenant, ada, "rejected");
            await UntilAsync(async () => await postgres.CountAsync("select count(*) from levee_event_rejected where drain = $1", name) == 1,
                TimeSpan.FromSeconds(5), "The event was never rejected.");
            await postgres.ExecuteAsync(LeveeSchema.ReplayRejected(name, null));

            // Each commit delivered by a run of its own, before the next commits.
            for (var i = 0; i < 40; i++)
            {
                var text = $"steady {i}";
                await CreateAsync(host, tenant, ada, text);
                await UntilAsync(() => drain.Events.Any(e => Text(e) == text), TimeSpan.FromSeconds(10), $"{text} was held back by the failing replay.");
            }

            // The failing replay tried at most once an interval in the process, never each run.
            var runs = drain.Batches.Count(b => !b.Replay && b.Events.Any(e => Text(e)?.StartsWith("steady", StringComparison.Ordinal) == true));
            Assert.InRange(Volatile.Read(ref replays), 1, runs / 4);

            Volatile.Write(ref refusing, false);
            var deadline = DateTime.UtcNow.AddSeconds(10);
            for (var i = 0; !drain.Batches.Any(b => b.Replay && b.Events.Any(e => Text(e) == "rejected")); i++)
            {
                Assert.True(DateTime.UtcNow < deadline, "The replay was never delivered while commits went on.");
                await CreateAsync(host, tenant, ada, $"still {i}");
                await Task.Delay(50, Ct);
            }
        }
        finally
        {
            await host.StopAsync(Ct);
        }
    }

    [Fact]
    public async Task What_commits_while_the_listener_is_down_is_delivered_as_it_listens_again()
    {
        var (drain, name, queue) = (new RecordingDrain(), Name(), Queue());
        using var host = Build(name, drain, queue);
        await host.StartAsync(Ct);
        try
        {
            await QuietAsync(host, name);
            var listener = host.Services.GetRequiredService<DrainWakeListener>();
            var (tenant, ada) = NewTenant();

            await postgres.ExecuteAsync("select pg_terminate_backend(pid) from pg_stat_activity where query = 'listen levee_drain_wake'");
            await CreateAsync(host, tenant, ada, "unheard");

            await UntilAsync(() => listener.Connects > 1, TimeSpan.FromSeconds(5), "The listener never listened again.");
            await UntilAsync(() => drain.Events.Any(e => Text(e) == "unheard"), TimeSpan.FromSeconds(5), "What committed while it was down was never delivered.");
        }
        finally
        {
            await host.StopAsync(Ct);
        }
    }

    private sealed class Told : IAuditCommitted
    {
        public List<string> Operations { get; } = [];

        public bool Throws { get; set; }

        public void Committed(AuditEntry entry)
        {
            lock (Operations)
            {
                Operations.Add(entry.Operation);
            }
            if (Throws)
            {
                throw new InvalidOperationException("an observer's bug");
            }
        }
    }

    [Fact]
    public async Task A_write_is_told_of_once_committed_never_once_its_commit_is_refused_and_an_observer_that_throws_changes_no_answer()
    {
        await postgres.ExecuteAsync("""
            create or replace function refuse_at_commit() returns trigger language plpgsql as $$
            begin raise exception 'refused at commit'; end $$;
            drop trigger if exists refuse_at_commit on notes;
            create constraint trigger refuse_at_commit after insert on notes deferrable initially deferred
              for each row when (new.text = 'refused at commit') execute function refuse_at_commit();
            """);
        var told = new Told();
        using var host = Build(Name(), new RecordingDrain(), Queue(), d => d.WakeOnCommit = false, o => o.Queues.Clear(),
            services: s => s.AddSingleton<IAuditCommitted>(told));
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (tenant, ada) = NewTenant();

        Assert.True((await dispatcher.SendAsync(new CreateNote(Guid.CreateVersion7(), tenant, "committed"), ada, Ct)).IsSuccess);
        Assert.False((await dispatcher.SendAsync(new CreateNote(Guid.CreateVersion7(), tenant, "refused at commit"), ada, Ct)).IsSuccess);
        await dispatcher.SendAsync(new ListNotes(tenant), ada, Ct);
        told.Throws = true;
        Assert.True((await dispatcher.SendAsync(new CreateNote(Guid.CreateVersion7(), tenant, "told, and it threw"), ada, Ct)).IsSuccess);

        Assert.Equal(["notes.create", "notes.create"], told.Operations);
        Assert.Equal(2, await postgres.CountAsync("select count(*) from notes where tenant = $1", tenant));
    }
}
