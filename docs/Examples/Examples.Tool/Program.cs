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
