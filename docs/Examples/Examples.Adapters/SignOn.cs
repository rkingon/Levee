using Examples.Application;
using Examples.Domain;
using Microsoft.EntityFrameworkCore;

namespace Examples.Adapters;

internal static class SignOnModel
{
    public const string ProvidersTable = "sign_on_providers";

    // begin-snippet: tenant-sign-on-mapping
    // A tenant's provider, keyed by the id its scheme's name carries, which its sealed secret is bound to: picked by the
    // tenant's write, never by the store. Isolated by its tenant in the migration, as each of the tenant's tables is.
    public static void MapSignOn(this ModelBuilder modelBuilder) =>
        modelBuilder.Entity<TenantSignOn>(e =>
        {
            e.ToTable(ProvidersTable);
            e.HasKey(p => p.Id);
            e.Property(p => p.Id).ValueGeneratedNever();
        });
    // end-snippet
}

internal sealed class EfTenantSignOns(AppDbContext db) : ITenantSignOns
{
    public void Add(TenantSignOn provider) => db.Set<TenantSignOn>().Add(provider);

    public Task<TenantSignOn?> FindAsync(Guid id, CancellationToken ct) => db.Set<TenantSignOn>().SingleOrDefaultAsync(p => p.Id == id, ct);
}
