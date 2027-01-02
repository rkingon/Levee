using Examples.Application;
using Examples.Domain;
using Microsoft.EntityFrameworkCore;

namespace Examples.Adapters;

internal static class AgreementModel
{
    public const string AgreementsTable = "agreements";

    public static void MapAgreements(this ModelBuilder modelBuilder) =>
        modelBuilder.Entity<Agreement>(e =>
        {
            e.ToTable(AgreementsTable);
            e.HasKey(a => a.Account);
        });
}

internal sealed class EfAgreements(AppDbContext db) : IAgreements
{
    public void Add(Agreement agreement) => db.Set<Agreement>().Add(agreement);

    public Task<Agreement?> FindAsync(string account, CancellationToken ct) => db.Set<Agreement>().SingleOrDefaultAsync(a => a.Account == account, ct);
}
