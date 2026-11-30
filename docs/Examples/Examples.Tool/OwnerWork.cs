using Examples.Adapters;
using Levee.EntityFrameworkCore;
using Levee.Oxbow;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Oxbow;

namespace Examples.Tool;

/// <summary>The owner's work, before the app runs: the database's migrations, Oxbow's side, then each role's grants, every deploy.</summary>
public static class OwnerWork
{
    /// <param name="owner">The schema owner's connection: the Tool runs as the owner, never the app's role.</param>
    /// <param name="app">The app's runtime role.</param>
    /// <param name="jobs">The role that works the queue.</param>
    public static async Task RunAsync(string owner, string app, string jobs, string[] args, CancellationToken ct)
    {
        using (LeveeOwner.Run())
        {
            await using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(owner).Options);
            await db.Database.MigrateAsync(ct);
        }
        await using var connection = new NpgsqlConnection(owner);
        await connection.OpenAsync(ct);

        // begin-snippet: tool-jobs-schema
        // Oxbow's tables, Levee's guard on them, the job table named for processes' keys: made once. After that, Oxbow's own
        // migrations from the version installed, then Levee's guard brought up to this release over what they made.
        string jobsSchema;
        await using (var installed = new NpgsqlCommand("select to_regclass('public.oxbow_migration') is not null", connection))
        {
            jobsSchema = (bool)(await installed.ExecuteScalarAsync(ct))! ? "" : LeveeJobsSchema.Create();
        }
        if (jobsSchema.Length == 0)
        {
            await using var version = new NpgsqlCommand("select coalesce(max(version), 0) from public.oxbow_migration", connection);
            var at = (int)(await version.ExecuteScalarAsync(ct))!;
            jobsSchema = string.Join("\n", OxbowSchema.GetMigrations(at).Select(m => m.Sql)) + "\n" + LeveeJobsSchema.Upgrade();
        }
        await using (var apply = new NpgsqlCommand(jobsSchema, connection))
        {
            await apply.ExecuteNonQueryAsync(ct);
        }
        // end-snippet

        // begin-snippet: tool-grants
        // Levee's grants reset the app's role to its allow-list, so Oxbow's follow them, in the same transaction: both hold, or
        // neither. Each is the Levee release's own definition, refreshed by upgrading the package, never a copy of what the tool
        // once printed.
        await using (var grant = await connection.BeginTransactionAsync(ct))
        {
            await using var grants = new NpgsqlCommand($"{LeveeSchema.Grants(app)}\n{LeveeJobsSchema.Grants(app, jobs)}", connection, grant);
            await grants.ExecuteNonQueryAsync(ct);
            await grant.CommitAsync(ct);
        }
        // end-snippet

        // begin-snippet: tool-first-operator
        // The first operator, before any exists to add one through the platform: the owner's own write, in its own transaction.
        // Row-level security binds the owner too (Levee forces it), and only the platform writes the operators every scope
        // reads, so the transaction is held across scopes first. Only into an empty table, two runs at once taking turns:
        // every later operator is added through an operation, by an operator.
        if (args is ["first-operator", var subject])
        {
            await using var seed = await connection.BeginTransactionAsync(ct);
            await LeveeOwner.AcrossScopesAsync(seed, ct);
            await using (var turn = new NpgsqlCommand($"lock table {AppDbContext.OperatorsTable} in share row exclusive mode", connection, seed))
            {
                await turn.ExecuteNonQueryAsync(ct);
            }
            await using var insert = new NpgsqlCommand($"""
                insert into {AppDbContext.OperatorsTable} ("Id", "Subject", "AddedAt")
                  select gen_random_uuid(), $1, now() where not exists (select 1 from {AppDbContext.OperatorsTable})
                """, connection, seed) { Parameters = { new() { Value = subject } } };
            await insert.ExecuteNonQueryAsync(ct);
            await seed.CommitAsync(ct);
        }
        // end-snippet
    }
}
