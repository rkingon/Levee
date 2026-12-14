using Levee.Generated;
using Microsoft.Extensions.DependencyInjection;
using Sample.Contracts;

namespace Levee.LoadTests;

/// <summary>
/// Throughput and latency against the pool's size, direct (Npgsql's pool is the limit) and through PgBouncer in transaction
/// mode (its server pool is, the app's client pool sized past the workers). Reads and writes run as separate cells, so a
/// faster cell's writes never make its own reads slower: reads on seeded tenants whose rows never change, then writes into
/// tenants of their own, cleared before the next cell's reads.
/// </summary>
internal static class Pool
{
    private static readonly int[] Aliased = [4, 8, 16, 32, 64];

    public static async Task RunAsync(LoadDatabase database, CancellationToken ct)
    {
        var args = database.Args;
        var pools = (args.Pools ?? [.. Aliased.Select(a => (long)a)]).Select(p => (int)p).ToList();
        var missing = pools.FirstOrDefault(p => !Aliased.Contains(p));
        if (args.Route != Route.Direct && missing > 0)
        {
            throw new ArgumentException($"PgBouncer has no alias for a pool of {missing}: pgbouncer.ini names {string.Join(", ", Aliased.Select(a => $"levee_load_p{a}"))}. "
                + $"Add levee_load_p{missing} there, or measure it --route direct.");
        }
        var concurrency = args.Concurrency ?? 64;
        var duration = args.Duration ?? TimeSpan.FromSeconds(30);
        var warmup = args.Warmup ?? TimeSpan.FromSeconds(5);
        var count = (int)(args.Tenants?[0] ?? 100);
        var readers = Enumerable.Range(0, count).Select(i => $"r-{i}").ToList();

        var report = new Report("Load: the pool");
        foreach (var line in await database.DescribeAsync(ct))
        {
            report.Line(line);
        }
        report.Line($"- Closed loop at {concurrency} workers, {duration.TotalSeconds:0}s a cell after {warmup.TotalSeconds:0}s of warmup; "
            + $"{count} read tenants of 20 notes and a team of 5 each.");

        if (args.Route != Route.Direct)
        {
            // Pooled numbers are reported only once pooling is shown to keep tenants apart.
            var proof = await Isolation.ProveAsync(database, ct);
            report.Heading("Isolation through PgBouncer").Table(["check", "result"], proof.Select(c => (IReadOnlyList<string>)[c.Check, c.Result]));
        }

        await Seeds.NotesAsync(database, readers, 20, ct);
        IReadOnlyDictionary<string, Guid> teams;
        using (var seeding = LoadHost.Build(database, AppRoute.Direct(args), new HostShape()))
        {
            teams = await Seeds.TeamsAsync(seeding, readers, 5, ct);
        }

        var rows = new List<IReadOnlyList<string>>();
        foreach (var route in Routes(args))
        {
            foreach (var pool in pools)
            {
                var at = route == Route.Direct ? AppRoute.Direct(args) : AppRoute.PgBouncer(args, $"levee_load_p{pool}");
                var shape = new HostShape { MaxPool = route == Route.Direct ? pool : concurrency + 8 };
                await database.ExecuteAsync("delete from notes where tenant like 'w-%'", ct);
                await database.ExecuteAsync("vacuum analyze notes", ct);
                using var host = LoadHost.Build(database, at, shape);
                var dispatcher = host.Services.GetRequiredService<Dispatcher>();

                var reads = await Driver.RunAsync(concurrency, warmup, duration, async (worker, n, token) =>
                {
                    var tenant = readers[(int)((worker + (n * concurrency)) % readers.Count)];
                    return n % 2 == 0
                        ? Outcome.Of("notes.list", (await dispatcher.SendAsync(new ListNotes(tenant), LoadMember.Of(tenant), token)).Error)
                        : Outcome.Of("teams.get", (await dispatcher.SendAsync(new GetTeam(teams[tenant], tenant), LoadMember.Of(tenant), token)).Error);
                }, ct);
                var writes = await Driver.RunAsync(concurrency, warmup, duration, async (worker, _, token) =>
                {
                    var tenant = $"w-{worker % count}";
                    return Outcome.Of("notes.create", (await dispatcher.SendAsync(new CreateNote(Guid.CreateVersion7(), tenant, "load"), LoadMember.Of(tenant), token)).Error);
                }, ct);
                foreach (var summary in reads.Summaries().Concat(writes.Summaries()))
                {
                    rows.Add([at.Name, pool.ToString(System.Globalization.CultureInfo.InvariantCulture), summary.Op, .. Markdown.Timed(summary)]);
                }
            }
        }
        report.Heading("Results").Table(["route", "pool", "operation", .. Markdown.TimedHeaders], rows, textColumns: 3);
        await report.WriteAsync(Program.Out(args), "pool", DateTimeOffset.UtcNow);
    }

    private static IEnumerable<Route> Routes(Arguments args) => args.Route == Route.Both ? [Route.Direct, Route.PgBouncer] : [args.Route];
}
