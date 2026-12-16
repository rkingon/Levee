using System.Collections.Concurrent;
using Levee.Generated;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Sample.Contracts;

namespace Levee.LoadTests;

/// <summary>
/// One tenant holding most of the workers, on the same few rows: its edits contend for a handful of notes and its members'
/// changes for one team's root, while the app role's <c>lock_timeout</c> bounds any wait. Run twice with the same mix, the
/// workers spread evenly and then hot, so the cold tenants' latency is read against what it was without a hot neighbour. A
/// worker keeps to its tenant, so <c>--hot-share</c> splits the workers, not the calls: each group's calls are reported.
/// </summary>
internal static class Hot
{
    private const int HotNotes = 8;

    private const int TeamSize = 20;

    public static async Task RunAsync(LoadDatabase database, CancellationToken ct)
    {
        var args = database.Args;
        var duration = args.Duration ?? TimeSpan.FromSeconds(60);
        var warmup = args.Warmup ?? TimeSpan.FromSeconds(5);
        var concurrency = args.Concurrency ?? 64;
        var count = (int)(args.Tenants?[0] ?? 20);
        if (count < 2)
        {
            throw new ArgumentException("A hot tenant needs cold ones beside it: --tenants 2 or more.");
        }
        var hotWorkers = HotWorkers(concurrency, args.HotShare);
        var tenants = Enumerable.Range(0, count).Select(i => $"h-{i}").ToList();
        var hot = tenants[0];

        var report = new Report("Load: a hot tenant");
        foreach (var line in await database.DescribeAsync(ct))
        {
            report.Line(line);
        }

        var notes = await Seeds.NotesAsync(database, tenants, HotNotes, ct);
        using var host = LoadHost.Build(database, AppRoute.Direct(args), new HostShape { MaxPool = concurrency + 8, LockTimeout = args.LockTimeout });
        var teams = await Seeds.TeamsAsync(host, tenants, TeamSize, ct);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var versions = new ConcurrentDictionary<Guid, uint>();
        foreach (var tenant in tenants)
        {
            foreach (var note in Seeds.Must(await dispatcher.SendAsync(new ListNotes(tenant), LoadMember.Of(tenant), ct), "notes.list"))
            {
                versions[note.Id] = note.Version;
            }
        }
        var timeout = await LoadHost.LockTimeoutAsync(host, ct);
        report.Line($"- Direct, {concurrency} workers, {duration.TotalSeconds:0}s a run after {warmup.TotalSeconds:0}s of warmup, {count} tenants of "
            + $"{HotNotes} notes and a team of {TeamSize}. Each worker in turn writes a note, edits one of its tenant's {HotNotes} (the version it last saw), "
            + $"and adds or takes off its own member of its tenant's team, keeping to its tenant: hot, {hotWorkers} of the {concurrency} workers are on one "
            + $"tenant, so its share of the calls is however fast it answers. The app role's lock_timeout: {timeout}.");

        var rows = new List<IReadOnlyList<string>>();
        var locks = new List<IReadOnlyList<string>>();
        var groups = new List<IReadOnlyList<string>>();
        foreach (var name in new[] { "spread", "hot" })
        {
            // Each worker's own member of its tenant's team, added and taken off in turn, so the team stays the size it started.
            var members = Enumerable.Range(0, concurrency).Select(_ => (Id: Guid.CreateVersion7(), In: false)).ToArray();
            string TenantOf(int worker) => name == "hot"
                ? worker < hotWorkers ? hot : tenants[1 + (worker % (count - 1))]
                : tenants[worker % count];

            using var sampling = CancellationTokenSource.CreateLinkedTokenSource(ct);
            // Its own cancellation ends the sampling and returns what it saw; anything else it hits fails the run, never a measured zero.
            var sampler = Task.Run(() => SampleLocksAsync(database, sampling.Token), CancellationToken.None);
            var run = await Driver.RunAsync(concurrency, warmup, duration, async (worker, n, token) =>
            {
                var tenant = TenantOf(worker);
                var heat = tenant == hot ? "hot" : "cold";
                var caller = LoadMember.Of(tenant);
                switch (n % 3)
                {
                    case 0:
                        return Outcome.Of($"notes.create, {heat}", (await dispatcher.SendAsync(new CreateNote(Guid.CreateVersion7(), tenant, "hot"), caller, token)).Error);
                    case 1:
                        var note = notes[tenant].ElementAt((int)((worker + n) % HotNotes));
                        var edited = await dispatcher.SendAsync(new EditNote(note, tenant, $"edit {n}", versions[note]), caller, token);
                        if (edited.IsSuccess)
                        {
                            versions.AddOrUpdate(note, edited.Value.Version, (_, seen) => Math.Max(seen, edited.Value.Version));
                        }
                        return Outcome.Of($"notes.edit, {heat}", edited.Error);
                    default:
                        var (id, joined) = members[worker];
                        var changed = joined
                            ? await dispatcher.SendAsync(new RemoveMember(teams[tenant], tenant, id), caller, token)
                            : await dispatcher.SendAsync(new AddMember(teams[tenant], tenant, id, $"w{worker}@{tenant}.load"), caller, token);
                        if (changed.IsSuccess)
                        {
                            members[worker] = (id, !joined);
                        }
                        return Outcome.Of($"teams.{(joined ? "remove" : "add")}_member, {heat}", changed.Error);
                }
            }, ct);
            await sampling.CancelAsync();
            var (waiters, longest) = await sampler;
            var summaries = run.Summaries();
            rows.AddRange(summaries.Select(s => (IReadOnlyList<string>)[name, s.Op, .. Markdown.Timed(s)]));
            foreach (var heat in new[] { "hot", "cold" })
            {
                bool InGroup(int worker) => (TenantOf(worker) == hot) == (heat == "hot");
                var workers = Enumerable.Range(0, concurrency).Where(InGroup).ToList();
                // By the worker that sent each call, never its operation's name: a call that threw is named for no tenant.
                var calls = run.Samples.Where(s => InGroup(s.Worker)).ToList();
                groups.Add([name, heat, Markdown.Number(workers.Count), Markdown.Number(workers.Select(TenantOf).Distinct().Count()),
                    Markdown.Number(calls.Count), Markdown.Number(calls.Count(s => s.Error is null))]);
            }
            locks.Add([name, Markdown.Number(waiters), Markdown.Latency(longest)]);

            // Each worker's member taken off again, so the second run's team starts the size the first's did.
            for (var worker = 0; worker < concurrency; worker++)
            {
                if (members[worker].In)
                {
                    var tenant = TenantOf(worker);
                    Seeds.Must(await dispatcher.SendAsync(new RemoveMember(teams[tenant], tenant, members[worker].Id), LoadMember.Of(tenant), ct), "teams.remove_member");
                }
            }
        }
        report.Heading("Each group: its workers, the tenants they kept to, and the calls they completed")
            .Table(["traffic", "tenant", "workers", "tenants", "calls completed", "ok"], groups, textColumns: 2);
        report.Heading("Results").Table(["traffic", "operation", .. Markdown.TimedHeaders], rows, textColumns: 2);
        report.Heading("Lock waits, sampled every 100ms").Table(["traffic", "most sessions waiting at once", "longest sampled wait"], locks);
        await report.WriteAsync(Program.Out(args), "hot", DateTimeOffset.UtcNow);
    }

    /// <summary>
    /// The workers the hot tenant keeps of <paramref name="concurrency"/> at <paramref name="share"/>, the rest on the cold
    /// tenants: refused where either group would be empty, as there'd be nothing to read the other against.
    /// </summary>
    internal static int HotWorkers(int concurrency, double share)
    {
        var hot = (int)Math.Round(concurrency * share);
        if (hot < 1 || hot >= concurrency)
        {
            throw new ArgumentException($"--hot-share {share} of {concurrency} workers puts {hot} on the hot tenant and {concurrency - hot} on the others, "
                + "and each needs one at least. Fix: --concurrency 2 or more, and a --hot-share that leaves a worker on each side (0.9 of 64 puts 58 and 6).");
        }
        return hot;
    }

    /// <summary>
    /// The app role's sessions waiting on a lock, from <c>pg_locks</c>' own wait start: sampled, so a wait shorter than the
    /// interval can be missed, and the longest is the longest seen.
    /// </summary>
    private static async Task<(long Waiters, TimeSpan Longest)> SampleLocksAsync(LoadDatabase database, CancellationToken ct)
    {
        var (most, longest) = (0L, TimeSpan.Zero);
        await using var connection = await database.Owner.OpenConnectionAsync(CancellationToken.None);
        await using var command = new NpgsqlCommand("""
            select count(distinct l.pid), coalesce(extract(epoch from max(now() - l.waitstart)), 0)::float8
            from pg_locks l join pg_stat_activity a on a.pid = l.pid
            where not l.granted and a.usename = $1 and a.datname = $2
            """, connection);
        command.Parameters.AddWithValue(LoadDatabase.AppRole);
        command.Parameters.AddWithValue(LoadDatabase.Name);
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(100));
        try
        {
            while (await timer.WaitForNextTickAsync(ct))
            {
                await using var read = await command.ExecuteReaderAsync(ct);
                await read.ReadAsync(ct);
                most = Math.Max(most, read.GetInt64(0));
                var wait = TimeSpan.FromSeconds(read.GetDouble(1));
                longest = wait > longest ? wait : longest;
            }
        }
        catch (OperationCanceledException)
        {
        }
        return (most, longest);
    }
}
