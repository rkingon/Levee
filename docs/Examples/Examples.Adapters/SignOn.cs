using Examples.Application;
using Examples.Domain;
using Levee;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Examples.Adapters;

internal static class SignOnModel
{
    public const string ProvidersTable = "sign_on_providers";

    public const string DomainsTable = "sign_on_domains";

    public const string ProviderKey = "PK_sign_on_providers";

    public const string OneVerified = "sign_on_domains_one_verified";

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

    // begin-snippet: sign-on-domain-mapping
    // One verified claim per domain, across every tenant: the database's unique index holds it, since no tenant's write can
    // see another's rows to look first. Claims stay one per tenant and domain, verified or not.
    public static void MapSignOnDomains(this ModelBuilder modelBuilder) =>
        modelBuilder.Entity<SignOnDomain>(e =>
        {
            e.ToTable(DomainsTable);
            e.HasKey(d => d.Id);
            e.HasIndex(d => new { d.Tenant, d.Name }).IsUnique();
            e.HasIndex(d => d.Name).IsUnique().HasFilter("\"Verified\"").HasDatabaseName(OneVerified);
        });
    // end-snippet
}

// begin-snippet: tenant-sign-on-kept
internal sealed class EfTenantSignOns(AppDbContext db, IFlush flush) : ITenantSignOns
{
    public Task<TenantSignOn?> FindAsync(Guid id, CancellationToken ct) => db.Set<TenantSignOn>().SingleOrDefaultAsync(p => p.Id == id, ct);

    // Read committed, so the read after the lock sees a provider committed while it waited.
    public async Task<TenantSignOn?> FindConfiguringAsync(string tenant, Guid id, CancellationToken ct)
    {
        await db.Database.ExecuteSqlAsync($"select pg_advisory_xact_lock(hashtextextended('sign_on_providers:' || {tenant} || ':' || {id}, 0))", ct);
        return await FindAsync(id, ct);
    }

    // Written now, so the key judges it here: refused, the operation fails, and nothing it wrote commits.
    public async Task<bool> TryAddAsync(TenantSignOn provider, CancellationToken ct)
    {
        db.Set<TenantSignOn>().Add(provider);
        try
        {
            await flush.FlushAsync(ct);
            return true;
        }
        catch (DbUpdateException e) when (e.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: SignOnModel.ProviderKey })
        {
            return false;
        }
    }
}
// end-snippet

// begin-snippet: sign-on-domain-verified
internal sealed class EfSignOnDomains(AppDbContext db, IFlush flush) : ISignOnDomains
{
    public void Add(SignOnDomain domain) => db.Set<SignOnDomain>().Add(domain);

    public Task<SignOnDomain?> FindAsync(string name, CancellationToken ct) => db.Set<SignOnDomain>().SingleOrDefaultAsync(d => d.Name == name, ct);

    // Read committed, so the read after the lock sees a claim committed while it waited.
    public async Task<SignOnDomain?> FindClaimingAsync(string tenant, string name, CancellationToken ct)
    {
        await db.Database.ExecuteSqlAsync($"select pg_advisory_xact_lock(hashtextextended('sign_on_domains:' || {tenant} || ':' || {name}, 0))", ct);
        return await FindAsync(name, ct);
    }

    // Written now, so the index judges it here: refused, the operation fails, and nothing it wrote commits.
    public async Task<bool> KeepVerifiedAsync(CancellationToken ct)
    {
        try
        {
            await flush.FlushAsync(ct);
            return true;
        }
        catch (DbUpdateException e) when (e.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: SignOnModel.OneVerified })
        {
            return false;
        }
    }
}
// end-snippet

internal sealed class EfSignOnProviders(AppDbContext db) : ISignOnProviders
{
    // Across every tenant's claims, a platform read: the index leaves one verified claim to find.
    public async Task<string?> RoutedAsync(string domain, CancellationToken ct)
    {
        if (SignOnDomain.Canonical(domain) is not { } name)
        {
            return null;
        }
        var verified = await db.Set<SignOnDomain>().Where(d => d.Name == name && d.Verified).Select(d => new { d.Tenant, d.Provider }).SingleOrDefaultAsync(ct);
        return verified is null ? null : SchemeName.Of(verified.Tenant, verified.Provider);
    }

    // In the tenant's scope its scheme's name says.
    public async Task<bool> VerifiedAsync(string scheme, string domain, CancellationToken ct) =>
        SchemeName.ProviderOf(scheme) is { } provider && SignOnDomain.Canonical(domain) is { } name
        && await db.Set<SignOnDomain>().AnyAsync(d => d.Provider == provider && d.Name == name && d.Verified, ct);
}
