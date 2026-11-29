using Levee.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace Examples.Adapters;

// begin-snippet: separate-context
[SeparateContext("OpenIddict")]
public sealed class IdentityDb(DbContextOptions<IdentityDb> options) : DbContext(options)
{
    protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.HasDefaultSchema("identity");
}
// end-snippet
