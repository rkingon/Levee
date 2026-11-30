using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Examples.Adapters;

// begin-snippet: postgres-design-time
// For dotnet ef alone: a migration is written from the model, with no database, so nothing connects here.
internal sealed class DesignTimeAppDbContext : IDesignTimeDbContextFactory<AppDbContext>
{
    public AppDbContext CreateDbContext(string[] args) => new(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql("Host=localhost").Options);
}
// end-snippet
