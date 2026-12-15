using System.Globalization;
using Levee.EntityFrameworkCore;
using Npgsql;

namespace Levee.LoadTests;

/// <summary>
/// What row-level security costs against the number of tenants and the table's size: the same statement in the same
/// transaction shape, by the app role under its scope and by the owner, whom no policy holds. Only matched pairs: a point read
/// by id, and a count of one tenant's rows. Each cell's plan, as the app role runs it, is kept with the numbers.
/// </summary>
internal static class Rls
{
    private static readonly (string Op, string Sql)[] Statements =
    [
        ("point read", "select id, tenant, text from notes where id = $1"),
        ("tenant count", "select count(*) from notes where tenant = $1"),
    ];

    public static async Task RunAsync(LoadDatabase database, CancellationToken ct)
    {
        var args = database.Args;
        var tenantCounts = args.Tenants ?? [10, 100, 1_000, 10_000];
        var rowCounts = args.Rows ?? [10_000, 1_000_000];
        var duration = args.Duration ?? TimeSpan.FromSeconds(10);
        var warmup = args.Warmup ?? TimeSpan.FromSeconds(2);
        var concurrency = args.Concurrency ?? 16;
        var settings = LoadDatabase.Settings(args.Postgres, LoadDatabase.Name);
        await using var app = LeveeDataSource.Create(settings, database.Environment, "app", o => o.Builder = b => b.ConnectionStringBuilder.MaxPoolSize = concurrency);
        await using var owner = LeveeDataSource.Create(settings, database.Environment, "owner", o => o.Builder = b => b.ConnectionStringBuilder.MaxPoolSize = concurrency);

        var report = new Report("Load: row-level security against tenants and rows");
        foreach (var line in await database.DescribeAsync(ct))
        {
            report.Line(line);
        }
        report.Line($"- Direct, by hand: begin, read only, the scope, the statement, commit. {duration.TotalSeconds:0}s a cell "
            + $"after {warmup.TotalSeconds:0}s of warmup, at 1 worker and at {concurrency}. `notes (tenant)` is indexed.");

        var rows = new List<IReadOnlyList<string>>();
        var plans = new List<(string Cell, string Plan)>();
        foreach (var tenants in tenantCounts)
        {
            foreach (var size in rowCounts)
            {
                var targets = await SeedAsync(database, tenants, size, ct);
                var cell = $"{Markdown.Number(tenants)} tenants, {Markdown.Number(size)} rows";
                plans.Add((cell, await PlanAsync(app, targets[0], ct)));
                foreach (var workers in new[] { 1, concurrency })
                {
                    foreach (var (op, sql) in Statements)
                    {
                        var held = await MeasureAsync(app, op, sql, targets, workers, warmup, duration, ct);
                        var bare = await MeasureAsync(owner, op, sql, targets, workers, warmup, duration, ct);
                        rows.Add([Markdown.Number(tenants), Markdown.Number(size), Markdown.Number(size / tenants), op, workers.ToString(CultureInfo.InvariantCulture),
                            Markdown.Latency(held.P50), Markdown.Latency(held.P99), Markdown.Number(held.OkPerSecond),
                            Markdown.Latency(bare.P50), Markdown.Latency(bare.P99), Markdown.Number(bare.OkPerSecond),
                            Markdown.Latency(held.P50 - bare.P50), held.ErrorText + bare.ErrorText]);
                    }
                }
            }
        }
        report.Heading("Results").Table(
            ["tenants", "rows", "rows a tenant", "statement", "workers", "app p50", "app p99", "app ok/s", "owner p50", "owner p99", "owner ok/s", "Δ p50", "errors"],
            rows, textColumns: 4);
        report.Heading("Plans, as the app role runs the tenant count");
        foreach (var (cell, plan) in plans)
        {
            report.Line($"{cell}:").Line("").Code(plan);
        }
        await report.WriteAsync(Program.Out(args), "rls", DateTimeOffset.UtcNow);
    }

    /// <summary>The table holds only this cell's rows, spread evenly; a thousand of them to read, each with its tenant's row count.</summary>
    private static async Task<IReadOnlyList<Target>> SeedAsync(LoadDatabase database, long tenants, long rows, CancellationToken ct)
    {
        await using var connection = await database.Owner.OpenConnectionAsync(ct);
        await LoadDatabase.Execute(connection, string.Create(CultureInfo.InvariantCulture, $"""
            truncate notes;
            insert into notes (id, tenant, text, created_at)
              select gen_random_uuid(), 't-' || (g % {tenants}), 'note ' || g, now() from generate_series(1, {rows}) g;
            """), ct);
        // A statement of its own: VACUUM runs in no transaction, a batch's implicit one included.
        await LoadDatabase.Execute(connection, "vacuum analyze notes", ct);
        var targets = new List<Target>();
        await using var command = new NpgsqlCommand("""
            select n.id, n.tenant, c.rows from (select id, tenant from notes order by random() limit 1000) n
            join (select tenant, count(*) as rows from notes group by tenant) c using (tenant)
            """, connection);
        await using var read = await command.ExecuteReaderAsync(ct);
        while (await read.ReadAsync(ct))
        {
            targets.Add(new(read.GetGuid(0), read.GetString(1), read.GetInt64(2)));
        }
        return targets;
    }

    private static async Task<Summary> MeasureAsync(NpgsqlDataSource source, string op, string sql, IReadOnlyList<Target> targets,
        int workers, TimeSpan warmup, TimeSpan duration, CancellationToken ct)
    {
        var run = await Driver.RunAsync(workers, warmup, duration, async (worker, n, token) =>
        {
            var (id, tenant, rows) = targets[(int)((worker + (n * workers)) % targets.Count)];
            await using var connection = await source.OpenConnectionAsync(token);
            await using var transaction = await connection.BeginTransactionAsync(token);
            await using (var readOnly = new NpgsqlCommand("set transaction read only", connection, transaction))
            {
                await readOnly.ExecuteNonQueryAsync(token);
            }
            // The owner sets it too, though no policy reads it for the owner: the same round trips, so the difference is the policy's.
            await using (var scope = new NpgsqlCommand("select set_config('levee.scope', $1, true)", connection, transaction))
            {
                scope.Parameters.AddWithValue(tenant);
                await scope.ExecuteNonQueryAsync(token);
            }
            await using (var statement = new NpgsqlCommand(sql, connection, transaction))
            {
                statement.Parameters.AddWithValue(op == "point read" ? id : tenant);
                await using var read = await statement.ExecuteReaderAsync(token);
                // What was read is checked, not only that a row came back: a count under a policy that hides every row is still a row.
                if (!await read.ReadAsync(token))
                {
                    return new(op, "no row");
                }
                if (op == "point read" ? read.GetGuid(0) != id : read.GetInt64(0) != rows)
                {
                    return new(op, "wrong rows");
                }
            }
            await transaction.CommitAsync(token);
            return new(op);
        }, ct);
        return run.Summaries().Single();
    }

    /// <summary>The tenant count's plan under the policy, the tenant written in (ours, from the seed): a plan for a literal is what a reader can compare.</summary>
    private static async Task<string> PlanAsync(NpgsqlDataSource app, Target target, CancellationToken ct)
    {
        await using var connection = await app.OpenConnectionAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);
        await using (var scope = new NpgsqlCommand("select set_config('levee.scope', $1, true)", connection, transaction))
        {
            scope.Parameters.AddWithValue(target.Tenant);
            await scope.ExecuteNonQueryAsync(ct);
        }
        await using var explain = new NpgsqlCommand($"explain (analyze, buffers) select count(*) from notes where tenant = '{target.Tenant}'", connection, transaction);
        var lines = new List<string>();
        await using (var read = await explain.ExecuteReaderAsync(ct))
        {
            while (await read.ReadAsync(ct))
            {
                lines.Add(read.GetString(0));
            }
        }
        await transaction.RollbackAsync(ct);
        return string.Join('\n', lines);
    }

    /// <summary>A note to read, its tenant, and how many rows that tenant holds.</summary>
    private readonly record struct Target(Guid Id, string Tenant, long Rows);
}
