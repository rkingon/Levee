using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Levee.EntityFrameworkCore;

namespace Levee.Identity;

/// <summary>
/// Identity's users, their passwords' hashes, logins, tokens and passkeys: no roles, since who belongs where is the
/// scope's membership. Levee's own, connecting as the identity role.
/// </summary>
[SeparateContext("Microsoft.Extensions.Identity.Stores")]
internal sealed class LeveeUsersDb(DbContextOptions<LeveeUsersDb> options) : IdentityUserContext<IdentityUser>(options)
{
    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);
        builder.HasDefaultSchema(IdentitySchema.Name);
    }
}

/// <summary>OpenIddict's clients, authorizations, scopes and tokens. Levee's own, connecting as the identity role.</summary>
[SeparateContext("OpenIddict")]
internal sealed class LeveeIdentityServerDb(DbContextOptions<LeveeIdentityServerDb> options) : DbContext(options)
{
    protected override void OnModelCreating(ModelBuilder builder)
    {
        builder.HasDefaultSchema(IdentitySchema.Name);
        builder.UseOpenIddict();
    }
}
