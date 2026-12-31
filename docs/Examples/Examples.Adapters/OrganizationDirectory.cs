using Examples.Application;
using Microsoft.EntityFrameworkCore;

namespace Examples.Adapters;

// Read at the organization's level, where its pin is the one organization the policies show: no filter of the adapter's own. The
// projects' table answers here where its migration reads it by organization (EnableScopeParentIsolation); one each project
// alone reads (EnableScopePartitionReadOnly) shows none at the organization's level.
internal sealed class EfOrganizationDirectory(AppDbContext db) : IOrganizationDirectory
{
    public Task<string?> NameAsync(CancellationToken ct) =>
        db.Database.SqlQuery<string?>($"select name as \"Value\" from organization_profiles").FirstOrDefaultAsync(ct);

    public async Task<IReadOnlyList<string>> ProjectsAsync(CancellationToken ct) =>
        await db.Database.SqlQuery<string>($"""select "Id" as "Value" from projects order by "Id" """).ToListAsync(ct);
}
