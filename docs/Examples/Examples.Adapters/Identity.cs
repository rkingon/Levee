using Levee.EntityFrameworkCore;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace Examples.Adapters;

// begin-snippet: separate-context
[SeparateContext("OpenIddict")]
public sealed class IdentityDb(DbContextOptions<IdentityDb> options) : DbContext(options)
{
    protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.HasDefaultSchema("identity").UseOpenIddict();
}
// end-snippet

// begin-snippet: users-context
// ASP.NET Core Identity's entities are its Stores assembly's, so that's the library this context names.
[SeparateContext("Microsoft.Extensions.Identity.Stores")]
public sealed class UsersDb(DbContextOptions<UsersDb> options) : IdentityDbContext<IdentityUser>(options)
{
    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);
        builder.HasDefaultSchema("identity");
    }
}
// end-snippet
