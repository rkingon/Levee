using System.Diagnostics;
using Levee.LoadTests;

namespace Levee.Tests;

/// <summary>The load tests' measuring, apart from any database: what a run is asked for, its percentiles, its windows and its tables.</summary>
public sealed class LoadMeasureTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public void A_runs_options_are_read_with_their_units()
    {
        var (parsed, error) = Arguments.Parse(["rls", "--duration", "90s", "--tenants", "10,100,1k,10k", "--rows", "10k,1m", "--route", "pgbouncer",
            "--postgres", "db.local:6543", "--hot-share", "0.75", "--lock-timeout", "500ms"]);

        Assert.Null(error);
        Assert.Equal("rls", parsed!.Scenario);
        Assert.Equal(TimeSpan.FromSeconds(90), parsed.Duration);
        Assert.Equal([10L, 100, 1_000, 10_000], parsed.Tenants);
        Assert.Equal([10_000L, 1_000_000], parsed.Rows);
        Assert.Equal(Route.PgBouncer, parsed.Route);
        Assert.Equal(new Endpoint("db.local", 6543), parsed.Postgres);
        Assert.Equal(0.75, parsed.HotShare);
        Assert.Equal(TimeSpan.FromMilliseconds(500), parsed.LockTimeout);
        Assert.Null(parsed.Warmup);
    }

    [Theory]
    [InlineData(new string[0], "No scenario.")]
    [InlineData(new[] { "everything" }, "'everything' isn't a scenario.")]
    [InlineData(new[] { "pool", "--pools" }, "--pools needs a value.")]
    [InlineData(new[] { "pool", "--fast", "yes" }, "--fast isn't an option.")]
    [InlineData(new[] { "pool", "--duration", "10" }, "--duration '10' isn't a duration (30s, 10m, 500ms).")]
    [InlineData(new[] { "pool", "--tenants", "10,0" }, "--tenants '10,0' isn't a list of counts (10,100,1k).")]
    [InlineData(new[] { "hot", "--hot-share", "1" }, "--hot-share '1' isn't a share between 0 and 1.")]
    [InlineData(new[] { "pool", "--route", "7" }, "--route '7' isn't direct, pgbouncer or both.")]
    [InlineData(new[] { "pool", "--postgres", "localhost" }, "--postgres 'localhost' isn't host:port.")]
    public void A_wrong_option_is_named_with_what_it_should_be(string[] args, string expected)
    {
        var (parsed, error) = Arguments.Parse(args);

        Assert.Null(parsed);
        Assert.Equal(expected, error);
    }

    [Fact]
    public void A_percentile_is_the_nearest_rank()
    {
        long[] sorted = [.. Enumerable.Range(1, 100).Select(i => (long)i)];

        Assert.Equal(50, Summary.Percentile(sorted, 50));
        Assert.Equal(99, Summary.Percentile(sorted, 99));
        Assert.Equal(100, Summary.Percentile(sorted, 100));
        Assert.Equal(7, Summary.Percentile([7], 99));
        Assert.Equal(0, Summary.Percentile([], 50));
        Assert.Equal(2, Summary.Percentile([1, 2], 51));
    }

    [Fact]
    public void A_summary_counts_successes_per_second_and_times_every_step()
    {
        var ms = Stopwatch.Frequency / 1000;
        Sample[] samples =
        [
            new(0, 0, "notes.list", 2 * ms, null),
            new(0, 1, "notes.list", 4 * ms, null),
            new(0, 2, "notes.list", 40 * ms, "store.stale"),
            new(0, 3, "notes.list", 6 * ms, null),
        ];

        var summary = Summary.Of("notes.list", samples, TimeSpan.FromSeconds(2));

        Assert.Equal((4, 3, 1.5), (summary.Count, summary.Ok, summary.OkPerSecond));
        Assert.Equal(4, summary.P50.TotalMilliseconds, precision: 3);
        Assert.Equal(40, summary.P99.TotalMilliseconds, precision: 3);
        Assert.Equal("store.stale 1", summary.ErrorText);
    }

    [Fact]
    public void A_run_is_cut_into_windows_from_its_start()
    {
        var second = Stopwatch.Frequency;
        var run = new Run([new(0, 0, "a", 1, null), new(0, second / 2, "a", 1, null), new(0, second, "a", 1, null), new(0, 2 * second + 1, "a", 1, "x")], 0,
            TimeSpan.FromSeconds(2.5));

        var windows = run.Windows(TimeSpan.FromSeconds(1));

        Assert.Equal([0d, 1, 2], windows.Select(w => w.Start.TotalSeconds));
        Assert.Equal([2, 1, 1], windows.Select(w => w.Summaries.Single().Count));
        Assert.Equal(0, windows[2].Summaries.Single().OkPerSecond);
    }

    [Fact]
    public async Task A_closed_loop_keeps_only_what_ran_after_its_warmup()
    {
        // Each step moves the run's clock on by 10ms, so its warmup's steps and its measured ones are counted in steps, not
        // in how the machine schedules them.
        var (now, steps) = (0L, 0);
        var run = await Driver.RunAsync(2, TimeSpan.FromMilliseconds(50), TimeSpan.FromMilliseconds(100), (_, n, _) =>
        {
            Interlocked.Increment(ref steps);
            Interlocked.Add(ref now, Stopwatch.Frequency / 100);
            return ValueTask.FromResult(n % 2 == 0 ? new Outcome("even") : new Outcome("odd", "refused"));
        }, () => Volatile.Read(ref now), Ct);

        Assert.NotEmpty(run.Samples);
        Assert.True(run.Samples.Count < steps);
        Assert.All(run.Samples, s => Assert.True(s.At >= run.From));
        Assert.Equal(["even", "odd"], run.Summaries().Select(s => s.Op));
        Assert.All(run.Summaries().Single(s => s.Op == "odd").Errors.Keys, k => Assert.Equal("refused", k));
    }

    [Fact]
    public async Task A_group_of_workers_counts_every_call_they_sent_one_that_threw_included()
    {
        // The run's clock moves on only once both workers have sent a step: each sends some, however the machine schedules them.
        var (now, arrived, together) = (0L, 0, new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
        var run = await Driver.RunAsync(2, TimeSpan.Zero, TimeSpan.FromMilliseconds(100), async (worker, n, ct) =>
        {
            if (n == 0 && Interlocked.Increment(ref arrived) == 2)
            {
                together.SetResult();
            }
            await together.Task.WaitAsync(ct);
            Interlocked.Add(ref now, Stopwatch.Frequency / 100);
            return worker == 1 ? throw new TimeoutException() : new Outcome("notes.edit, hot");
        }, () => Volatile.Read(ref now), Ct);

        var (hotCalls, hotOk) = run.SentBy(w => w == 0);
        var (coldCalls, coldOk) = run.SentBy(w => w == 1);
        Assert.True(hotCalls > 0 && coldCalls > 0);
        Assert.Equal((hotCalls, 0), (hotOk, coldOk));
        Assert.Equal(run.Samples.Count, hotCalls + coldCalls);
    }

    [Theory]
    [InlineData(2, 0.9)]
    [InlineData(64, 0.001)]
    [InlineData(1, 0.5)]
    public void A_hot_share_that_leaves_either_group_without_a_worker_is_refused(int concurrency, double share) =>
        Assert.StartsWith($"--hot-share {share} of {concurrency} workers puts", Assert.Throws<ArgumentException>(() => Arguments.HotWorkers(concurrency, share)).Message,
            StringComparison.Ordinal);

    [Fact]
    public void A_hot_share_splits_the_workers() => Assert.Equal(58, Arguments.HotWorkers(64, 0.9));

    [Fact]
    public async Task A_burst_releases_every_caller_at_once_and_times_its_wall_clock()
    {
        var started = 0;
        var run = await Driver.BurstAsync(20, async (i, ct) =>
        {
            Interlocked.Increment(ref started);
            await Task.Delay(10, ct);
            return i == 3 ? throw new InvalidOperationException() : new Outcome("guest grant");
        }, Ct);

        Assert.Equal(20, started);
        Assert.Equal(20, run.Samples.Count);
        Assert.Equal((19, 1), (run.Samples.Count(s => s.Op == "guest grant"), run.Samples.Count(s => s.Error == nameof(InvalidOperationException))));
        Assert.True(run.Duration >= TimeSpan.FromMilliseconds(10));
    }

    [Fact]
    public void A_table_aligns_its_numbers_right_and_escapes_a_pipe()
    {
        var table = Markdown.Table(["route", "pool", "ok/s"], [["direct", "8", "1,204"], ["a|b", "16", "2,000"]], textColumns: 2);

        Assert.Equal("""
            | route | pool | ok/s |
            |---|---|---:|
            | direct | 8 | 1,204 |
            | a\|b | 16 | 2,000 |

            """.ReplaceLineEndings("\n"), table.ReplaceLineEndings("\n"));
        Assert.Throws<ArgumentException>(() => Markdown.Table(["a", "b"], [["only one"]]));
    }

    [Theory]
    [InlineData(0.0004123, "412.3 µs")]
    [InlineData(0.01234, "12.34 ms")]
    [InlineData(2.5, "2.50 s")]
    public void A_latency_is_written_in_the_unit_it_reads_best_in(double seconds, string expected) =>
        Assert.Equal(expected, Markdown.Latency(TimeSpan.FromSeconds(seconds)));
}
