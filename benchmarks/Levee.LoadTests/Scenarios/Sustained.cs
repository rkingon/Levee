using System.Globalization;
using Levee.Generated;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Sample.Contracts;

namespace Levee.LoadTests;

/// <summary>
/// Writes held for a long while, with Oxbow working the queue: whether latency drifts as the audit and the queue grow, what
/// autovacuum does about the dead rows, and whether the workers keep up. A note written later is a job enqueued in the
/// write's transaction (the outbox), run by the workers on the jobs login, directly connected.
/// </summary>
internal static class Sustained
{
    private static readonly TimeSpan Every = TimeSpan.FromSeconds(10);

    // Oxbow's default. A queue fetches at most once a cooldown (100 ms), so a handful of workers caps it below what the
    // writers enqueue, and the run would measure that cap.
    private const int Workers = 100;

    public static async Task RunAsync(LoadDatabase database, CancellationToken ct)
    {
        var args = database.Args;
        var duration = args.Duration ?? TimeSpan.FromMinutes(10);
        var warmup = args.Warmup ?? TimeSpan.FromSeconds(30);
        var concurrency = args.Concurrency ?? 32;
        var tenants = (int)(args.Tenants?[0] ?? 100);

        var report = new Report("Load: sustained writes");
        foreach (var line in await database.DescribeAsync(ct))
        {
            report.Line(line);
        }
        report.Line($"- Direct, {concurrency} workers for {duration.TotalMinutes:0.#} minutes after {warmup.TotalSeconds:0}s of warmup, over {tenants} tenants: "
            + $"7 in 10 `notes.create`, 3 in 10 `notes.create_later` (a job, enqueued with the write). Oxbow: {Workers} workers on the default queue, the app's pool sized for the writers and the workers both.");

        using var host = LoadHost.Build(database, AppRoute.Direct(args), new HostShape { MaxPool = concurrency + Workers + 8, Workers = Workers });
        await host.StartAsync(ct);
        try
        {
            var dispatcher = host.Services.GetRequiredService<Dispatcher>();
            await SentinelAsync(database, dispatcher, ct);

            using var watching = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var samples = new List<(TimeSpan At, Snapshot Snapshot)>();
            var started = DateTimeOffset.UtcNow;
            var watch = Task.Run(async () =>
            {
                using var timer = new PeriodicTimer(Every);
                do
                {
                    samples.Add((DateTimeOffset.UtcNow - started, await Snapshot.TakeAsync(database, watching.Token)));
                }
                while (await timer.WaitForNextTickAsync(watching.Token));
            }, watching.Token);

            var run = await Driver.RunAsync(concurrency, warmup, duration, async (worker, n, token) =>
            {
                var tenant = $"s-{(worker + (n * concurrency)) % tenants}";
                return n % 10 < 7
                    ? Outcome.Of("notes.create", (await dispatcher.SendAsync(new CreateNote(Guid.CreateVersion7(), tenant, "sustained"), LoadMember.Of(tenant), token)).Error)
                    : Outcome.Of("notes.create_later", (await dispatcher.SendAsync(new CreateNoteLater(tenant, "sustained later"), LoadMember.Of(tenant), token)).Error);
            }, ct);
            await DrainAsync(database, TimeSpan.FromMinutes(2), ct);
            await watching.CancelAsync();
            try
            {
                await watch;
            }
            catch (OperationCanceledException)
            {
            }
            samples.Add((DateTimeOffset.UtcNow - started, await Snapshot.TakeAsync(database, ct)));

            report.Heading("Latency, each window of the measured run").Table(["from", "operation", .. Markdown.TimedHeaders],
                run.Windows(Every).SelectMany(w => w.Summaries.Select(s => (IReadOnlyList<string>)[$"{w.Start.TotalSeconds:0}s", s.Op, .. Markdown.Timed(s)])),
                textColumns: 2);
            report.Heading("The database, every 10s from the warmup until the drain ends").Table(Snapshot.Headers, samples.Select(s => s.Snapshot.Row(s.At)), textColumns: 1);

            var windows = run.Windows(Every);
            var first = windows[0].Summaries;
            var last = windows[^1].Summaries;
            var minutes = (samples[^1].At - samples[0].At).TotalMinutes;
            report.Heading("Summary").Table(["measure", "value"],
            [
                .. run.Summaries().Select(s => (IReadOnlyList<string>)[$"{s.Op}, whole run", $"{Markdown.Number(s.OkPerSecond)} ok/s, p99 {Markdown.Latency(s.P99)}"]),
                .. first.Join(last, f => f.Op, l => l.Op, (f, l) => (IReadOnlyList<string>)[$"{f.Op} p99, first window → last", $"{Markdown.Latency(f.P99)} → {Markdown.Latency(l.P99)}"]),
                ["audit rows a minute, warmup to drain", Markdown.Number((samples[^1].Snapshot.AuditRows - samples[0].Snapshot.AuditRows) / Math.Max(minutes, 1e-9))],
                ["jobs completed", Markdown.Number(samples[^1].Snapshot.Completed)],
                ["jobs waiting or running after the drain (2 minutes at most)", Markdown.Number(samples[^1].Snapshot.Waiting + samples[^1].Snapshot.Running)],
                // A job's state at the drain: one that failed an attempt and then completed is counted completed.
                ["jobs discarded or still failing at the drain", Markdown.Number(samples[^1].Snapshot.Failing)],
            ]);
        }
        finally
        {
            await host.StopAsync(CancellationToken.None);
        }
        await report.WriteAsync(Program.Out(args), "sustained", DateTimeOffset.UtcNow);
    }

    /// <summary>Before anything is timed: a note written later is written, by the worker, as its caller, and audited.</summary>
    private static async Task SentinelAsync(LoadDatabase database, Dispatcher dispatcher, CancellationToken ct)
    {
        const string Tenant = "s-sentinel";
        var text = $"sentinel {Guid.NewGuid():N}";
        Seeds.Must(await dispatcher.SendAsync(new CreateNoteLater(Tenant, text), LoadMember.Of(Tenant), ct), "notes.create_later");
        var until = DateTimeOffset.UtcNow.AddSeconds(30);
        while (DateTimeOffset.UtcNow < until)
        {
            var written = (long)(await database.ScalarAsync($"select count(*) from notes where tenant = '{Tenant}' and text = '{text}'", ct))!;
            var audited = (long)(await database.ScalarAsync($"select count(*) from levee_audit where scope = '{Tenant}' and operation = 'notes.create' and subject = 'load-{Tenant}'", ct))!;
            if (written == 1 && audited >= 1)
            {
                return;
            }
            await Task.Delay(250, ct);
        }
        throw new InvalidOperationException("The sentinel job didn't write its note, audited as its caller, within 30s: the queue isn't working, so nothing sustained is measured.");
    }

    /// <summary>Until no job waits or runs, or <paramref name="within"/> passes; what's left is read from the last sample.</summary>
    private static async Task DrainAsync(LoadDatabase database, TimeSpan within, CancellationToken ct)
    {
        var until = DateTimeOffset.UtcNow + within;
        while (DateTimeOffset.UtcNow < until && await Snapshot.TakeAsync(database, ct) is not { Waiting: 0, Running: 0 })
        {
            await Task.Delay(1000, ct);
        }
    }

    /// <summary>What the database holds at a moment, read as the owner: Levee's jobs alone, never the app role's view of the queue.</summary>
    private sealed record Snapshot(long AuditRows, long AuditBytes, long Waiting, long Running, long Completed, long Failing, IReadOnlyList<(string Table, long Live, long Dead, long Autovacuums, string Last)> Tables)
    {
        private static readonly string[] Watched = ["notes", "levee_audit", "oxbow_job"];

        public static IReadOnlyList<string> Headers { get; } =
        [
            "at", "audit rows", "audit size", "jobs waiting", "running", "completed", "failing",
            .. Watched.SelectMany(t => new[] { $"{t} dead", $"{t} autovacuums" }),
        ];

        public IReadOnlyList<string> Row(TimeSpan at) =>
        [
            $"{at.TotalSeconds:0}s", Markdown.Number(AuditRows), Markdown.Bytes(AuditBytes), Markdown.Number(Waiting), Markdown.Number(Running),
            Markdown.Number(Completed), Markdown.Number(Failing),
            .. Tables.SelectMany(t => new[] { Markdown.Number(t.Dead), Markdown.Number(t.Autovacuums) }),
        ];

        public static async Task<Snapshot> TakeAsync(LoadDatabase database, CancellationToken ct)
        {
            await using var connection = await database.Owner.OpenConnectionAsync(ct);
            await using var command = new NpgsqlCommand("""
                select (select count(*) from levee_audit), pg_total_relation_size('levee_audit'),
                  count(*) filter (where state in ('available', 'scheduled', 'retryable')),
                  count(*) filter (where state = 'running'),
                  count(*) filter (where state = 'completed'),
                  count(*) filter (where state = 'discarded' or (state = 'retryable' and attempt > 1))
                from oxbow_job where kind like 'levee_operation%'
                """, connection);
            long audit, bytes, waiting, running, completed, failing;
            await using (var read = await command.ExecuteReaderAsync(ct))
            {
                await read.ReadAsync(ct);
                (audit, bytes, waiting, running, completed, failing) = (read.GetInt64(0), read.GetInt64(1), read.GetInt64(2), read.GetInt64(3), read.GetInt64(4), read.GetInt64(5));
            }
            await using var stats = new NpgsqlCommand("""
                select relname, n_live_tup, n_dead_tup, autovacuum_count, coalesce(last_autovacuum::text, '')
                from pg_stat_user_tables where relname = any($1) order by array_position($1, relname::text)
                """, connection);
            stats.Parameters.AddWithValue(Watched);
            var tables = new List<(string, long, long, long, string)>();
            await using (var read = await stats.ExecuteReaderAsync(ct))
            {
                while (await read.ReadAsync(ct))
                {
                    tables.Add((read.GetString(0), read.GetInt64(1), read.GetInt64(2), read.GetInt64(3), read.GetString(4)));
                }
            }
            return new(audit, bytes, waiting, running, completed, failing, tables);
        }
    }
}
