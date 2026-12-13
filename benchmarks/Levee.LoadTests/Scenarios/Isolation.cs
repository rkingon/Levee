using Levee.EntityFrameworkCore;
using Levee.Generated;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Sample.Contracts;

namespace Levee.LoadTests;

/// <summary>
/// Transaction pooling keeps tenants apart: on PgBouncer's one-backend alias, two clients and the dispatcher take turns on
/// the same server backend, alternating tenants, as the app role. Each scoped read returns exactly its tenant's rows; a read
/// with no scope set, straight after another tenant's commit on that backend, returns none, because the scope is the
/// transaction's own setting and ends with it. A failed check throws, and the run exits 1.
/// </summary>
internal static class Isolation
{
    private const string Alias = "levee_load_one";

    private const int Turns = 200;

    public static async Task RunAsync(LoadDatabase database, CancellationToken ct)
    {
        var report = new Report("Load: transaction-pool isolation");
        foreach (var line in await database.DescribeAsync(ct))
        {
            report.Line(line);
        }
        var checks = await ProveAsync(database, ct);
        report.Heading("Checks").Table(["check", "result"], checks.Select(c => (IReadOnlyList<string>)[c.Check, c.Result]));
        await report.WriteAsync(Program.Out(database.Args), "isolation", DateTimeOffset.UtcNow);
    }

    /// <summary>The proof, run on its own or before any pooled measurement; what it checked, each held.</summary>
    public static async Task<IReadOnlyList<(string Check, string Result)>> ProveAsync(LoadDatabase database, CancellationToken ct)
    {
        string[] tenants = ["iso-a", "iso-b"];
        var seeded = await Seeds.NotesAsync(database, tenants, 5, ct);
        var route = AppRoute.PgBouncer(database.Args, Alias);
        // Unpooled on the client: each of the two is one client connection to PgBouncer, held across its transactions.
        await using var clients = LeveeDataSource.Create(LoadDatabase.Settings(route.At, route.Database), database.Environment, "app", o => o.Builder = b =>
        {
            b.ConnectionStringBuilder.Pooling = false;
            b.ConnectionStringBuilder.NoResetOnClose = true;
        });
        await using var first = await clients.OpenConnectionAsync(ct);
        await using var second = await clients.OpenConnectionAsync(ct);
        var probe = new BackendProbe();
        using var host = LoadHost.Build(database, route, new HostShape { MaxPool = 1, Probe = probe });
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();

        var backends = new HashSet<int>();
        for (var turn = 0; turn < Turns; turn++)
        {
            var tenant = tenants[turn % 2];
            var (scoped, unscoped) = turn % 4 < 2 ? (first, second) : (second, first);

            var read = await ReadAsync(scoped, tenant, ct);
            Hold(read.User == LoadDatabase.AppRole, $"turn {turn}: the scoped read ran as {read.User}, not {LoadDatabase.AppRole}");
            Hold(read.Ids.SetEquals(seeded[tenant]), $"turn {turn}: {tenant}'s scoped read returned {read.Ids.Count} rows, not exactly its {seeded[tenant].Count}");
            backends.Add(read.Pid);

            var after = await ReadAsync(unscoped, scope: null, ct);
            Hold(after.Ids.Count == 0, $"turn {turn}: a read with no scope, after {tenant}'s commit on backend {read.Pid}, returned {after.Ids.Count} rows");
            backends.Add(after.Pid);

            probe.Reset();
            var listed = await dispatcher.SendAsync(new ListNotes(tenant), LoadMember.Of(tenant), ct);
            Hold(listed.IsSuccess, $"turn {turn}: notes.list in {tenant} answered {listed.Error?.Code}");
            Hold(probe.Last is { } seen && seen.User == LoadDatabase.AppRole, $"turn {turn}: the dispatched read's backend wasn't seen as {LoadDatabase.AppRole}");
            backends.Add(probe.Last!.Value.Pid);
            Hold(listed.Value.Select(n => n.Id).ToHashSet().SetEquals(seeded[tenant]), $"turn {turn}: notes.list in {tenant} returned {listed.Value.Count} notes, not exactly its own");
            Hold(backends.Count == 1, $"turn {turn}: {backends.Count} server backends served the alias's one pool ({string.Join(", ", backends)}): the proof needs one, reused");
        }

        // A write in one tenant is never read in the other, on the same backend.
        var written = Seeds.Must(await dispatcher.SendAsync(new CreateNote(Guid.CreateVersion7(), tenants[0], "written under the pool"), LoadMember.Of(tenants[0]), ct), "notes.create");
        var other = await ReadAsync(first, tenants[1], ct);
        Hold(!other.Ids.Contains(written.Id) && other.Ids.SetEquals(seeded[tenants[1]]), $"{tenants[1]}'s read after {tenants[0]}'s write didn't return exactly its own");
        var own = await ReadAsync(second, tenants[0], ct);
        Hold(own.Ids.Contains(written.Id), $"{tenants[0]}'s read didn't return its own write");
        Hold(backends.SetEquals([other.Pid, own.Pid]), "the write's reads ran on another backend");

        return
        [
            ("server backends that served every transaction", $"1 (pid {backends.Single()})"),
            ("turns, alternating tenants, each: a scoped read by hand, an unscoped read by the other client, a dispatched notes.list", $"{Turns}, all held"),
            ("role every transaction ran as", LoadDatabase.AppRole),
            ("rows a read with no scope returned after another tenant's commit", "0, every turn"),
            ("a write in one tenant, read in the other on the same backend", "not returned"),
        ];
    }

    private static async Task<(int Pid, string User, HashSet<Guid> Ids)> ReadAsync(NpgsqlConnection connection, string? scope, CancellationToken ct)
    {
        await using var transaction = await connection.BeginTransactionAsync(ct);
        if (scope is not null)
        {
            await using var set = new NpgsqlCommand("select set_config('levee.scope', $1, true)", connection, transaction);
            set.Parameters.AddWithValue(scope);
            await set.ExecuteNonQueryAsync(ct);
        }
        int pid;
        string user;
        await using (var who = new NpgsqlCommand("select pg_backend_pid(), current_user::text", connection, transaction))
        await using (var read = await who.ExecuteReaderAsync(ct))
        {
            await read.ReadAsync(ct);
            (pid, user) = (read.GetInt32(0), read.GetString(1));
        }
        // No tenant in the query: the policy alone decides what's returned.
        var ids = new HashSet<Guid>();
        await using (var notes = new NpgsqlCommand("select id from notes", connection, transaction))
        await using (var read = await notes.ExecuteReaderAsync(ct))
        {
            while (await read.ReadAsync(ct))
            {
                ids.Add(read.GetGuid(0));
            }
        }
        await transaction.CommitAsync(ct);
        return (pid, user, ids);
    }

    private static void Hold(bool held, string failure)
    {
        if (!held)
        {
            throw new IsolationFailed(failure);
        }
    }
}

internal sealed class IsolationFailed(string message) : Exception($"Transaction-pool isolation didn't hold: {message}");
