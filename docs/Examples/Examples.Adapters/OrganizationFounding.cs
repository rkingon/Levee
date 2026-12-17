using Levee;
using Levee.Organizations;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Examples.Adapters;

// begin-snippet: admin-parent-founding
// The app's own row for an organization staff found through Levee's levee.orgs.found: in the founding's transaction, so a
// founding refused leaves no row, and a row refused founds nothing.
internal sealed class OrganizationFounding(AppDbContext db) : IParentFounding
{
    public async Task<Result<Unit>> FoundAsync(string parent, string owner, OperationContext context, CancellationToken ct)
    {
        await db.Database.ExecuteSqlAsync($"insert into organizations (id, created_by) values ({parent}, {owner})", ct);
        return Unit.Value;
    }
}

public static class OrganizationFoundingRegistration
{
    public static IServiceCollection AddOrganizationFounding(this IServiceCollection services) => services.AddScoped<IParentFounding, OrganizationFounding>();
}
// end-snippet
