using Examples.Application;
using Microsoft.EntityFrameworkCore;

namespace Examples.Adapters;

// The profiles are under EnableScopeParentWrites, so the update reaches the pinned organization's row, or none.
internal sealed class EfOrganizationProfiles(AppDbContext db) : IOrganizationProfiles
{
    public Task<int> RenameAsync(string organization, string name, CancellationToken ct) =>
        db.Database.ExecuteSqlAsync($"""update organization_profiles set name = {name} where "OrganizationId" = {organization}""", ct);

    public Task RetireAsync(string organization, CancellationToken ct) =>
        db.Database.ExecuteSqlAsync($"""delete from organization_profiles where "OrganizationId" = {organization}""", ct);
}
