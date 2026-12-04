using Examples.Adapters;
using Levee;
using Levee.EntityFrameworkCore;
using Levee.Oxbow;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Examples.Tool;

/// <summary>The owner's work, before the app runs: the database's migrations, Oxbow's side, then each role's grants, every deploy.</summary>
public static class OwnerWork
{
    /// <param name="owner">The schema owner's data source: the Tool runs as the owner, never the app's role.</param>
    /// <param name="app">The app's runtime role.</param>
    /// <param name="jobs">The role that works the queue.</param>
    public static async Task RunAsync(NpgsqlDataSource owner, string app, string jobs, string[] args, CancellationToken ct)
    {
        using (LeveeOwner.Run())
        {
            await using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(owner).Options);
            await db.Database.MigrateAsync(ct);
        }
        await using var connection = await owner.OpenConnectionAsync(ct);

        // begin-snippet: tool-jobs-schema
        // Oxbow's tables, Levee's guard on them, the job table named for processes' keys, every deploy: installed the first
        // time, and after that Oxbow's migrations past the version installed, with Levee's guard brought up to this release.
        await using (var jobsSchema = new NpgsqlCommand(LeveeJobsSchema.Create(), connection))
        {
            await jobsSchema.ExecuteNonQueryAsync(ct);
        }
        // end-snippet

        // begin-snippet: tool-roles
        // The app's logins, made the first time and held every deploy to what the grants accept: no superuser, no bypassing
        // row-level security, no making roles or databases. Their passwords are the Tool's to set from its secrets.
        await using (var roles = new NpgsqlCommand(LeveeSchema.Roles(app, jobs), connection))
        {
            await roles.ExecuteNonQueryAsync(ct);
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

        // begin-snippet: tool-claims-backfill
        // Before routing reads the claims: every text written before they were, its delivery's claim and its conversation's
        // route, once live writes already claim both. A claim made live since is kept, so a conversation begun during the
        // backfill stays where it began.
        if (args is ["backfill-claims"])
        {
            await using var backfill = await connection.BeginTransactionAsync(ct);
            await LeveeOwner.AcrossScopesAsync(backfill, ct);
            await using var texts = new NpgsqlCommand("select project, connection, event_id, line, phone from inbound_texts order by id", connection, backfill);
            List<(string Project, string Connection, string EventId, string Line, string Phone)> written = [];
            await using (var read = await texts.ExecuteReaderAsync(ct))
            {
                while (await read.ReadAsync(ct))
                {
                    written.Add((read.GetString(0), read.GetString(1), read.GetString(2), read.GetString(3), read.GetString(4)));
                }
            }
            foreach (var text in written)
            {
                await LeveeOwner.BackfillClaimAsync(backfill, ClaimKind.Dedup, $"event:{text.Connection}:{text.EventId}", text.Project, ct);
                await LeveeOwner.BackfillClaimAsync(backfill, ClaimKind.Route, $"conversation:{text.Line}:{text.Phone}", text.Project, ct);
            }
            await backfill.CommitAsync(ct);
        }
        // end-snippet
    }
}
