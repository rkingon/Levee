using Examples.Adapters;
using Levee.EntityFrameworkCore;
using Levee.Oxbow;
using Microsoft.EntityFrameworkCore;
using Npgsql;

// The owner's work, before the app runs: the database's migrations, then each role's grants, every deploy.
var owner = Environment.GetEnvironmentVariable("ConnectionStrings__Owner")
    ?? throw new InvalidOperationException("ConnectionStrings__Owner is the schema owner's connection: the Tool runs as the owner, never the app's role.");

using (LeveeOwner.Run())
{
    await using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(owner).Options);
    await db.Database.MigrateAsync();
}

// begin-snippet: tool-grants
// Levee's grants reset the app's role to its allow-list, so Oxbow's follow them, in the same transaction: both hold, or
// neither. Each is the Levee release's own definition, refreshed by upgrading the package, never a copy of what the tool
// once printed.
await using var connection = new NpgsqlConnection(owner);
await connection.OpenAsync();
await using (var grant = await connection.BeginTransactionAsync())
{
    await using var grants = new NpgsqlCommand($"{LeveeSchema.Grants("app")}\n{LeveeJobsSchema.Grants("app", "jobs")}", connection, grant);
    await grants.ExecuteNonQueryAsync();
    await grant.CommitAsync();
}
// end-snippet

// begin-snippet: tool-first-operator
// The first operator, before any exists to add one through the platform: the owner's own write, in its own transaction.
// Row-level security binds the owner too (Levee forces it), and only the platform writes the operators every scope
// reads, so the transaction is held across scopes first. Every later operator is added through an operation.
if (args is ["first-operator", var subject])
{
    await using var seed = await connection.BeginTransactionAsync();
    await LeveeOwner.AcrossScopesAsync(seed, CancellationToken.None);
    await using var insert = new NpgsqlCommand(
        $"insert into {AppDbContext.OperatorsTable} (\"Id\", \"Subject\", \"AddedAt\") values (gen_random_uuid(), $1, now()) on conflict (\"Subject\") do nothing",
        connection, seed) { Parameters = { new() { Value = subject } } };
    await insert.ExecuteNonQueryAsync();
    await seed.CommitAsync();
}
// end-snippet
