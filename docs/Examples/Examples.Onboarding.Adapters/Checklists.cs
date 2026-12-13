using Examples.Onboarding.Application;
using Examples.Onboarding.Domain;
using Levee.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace Examples.Onboarding.Adapters;

// begin-snippet: module-model
internal static class OnboardingModel
{
    [ModuleModel]
    internal static void Map(ModelBuilder modelBuilder) =>
        modelBuilder.Entity<Checklist>(e =>
        {
            e.ToTable("onboarding_checklists");
            e.HasKey(c => c.Id);
            e.Property(c => c.Id).ValueGeneratedNever(); // the id the module assigns: a row keeping a sealed credential refuses a key the store generates
            e.HasScopeIsolation(c => c.Tenant); // installed by the app's migration, held to at the Host's start
        });
}
// end-snippet

// begin-snippet: module-repository
// The app's context, which the module can't name: DbContext is the operation's own instance of it.
internal sealed class EfChecklists(DbContext db) : IChecklists
{
    public void Add(Checklist checklist) => db.Set<Checklist>().Add(checklist);

    public Task<Checklist?> FindAsync(Guid id, CancellationToken ct) => db.Set<Checklist>().SingleOrDefaultAsync(c => c.Id == id, ct);
}
// end-snippet
