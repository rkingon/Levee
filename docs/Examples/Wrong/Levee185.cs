// fires: LEVEE185
// role: Adapter
using Levee.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace Examples.Wrong.Levee185;

public static class OnboardingModel
{
    // begin-snippet: levee185-wrong
    [ModuleModel]
    public static void Map(ModelBuilder modelBuilder) => modelBuilder.Entity<Checklist>(e => e.ToTable("onboarding_checklists"));
    // end-snippet
}

public sealed class Checklist
{
    public Guid Id { get; private set; }
}
