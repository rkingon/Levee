// The scaffolding dotnet ef runs, composed by EF's own builder from what the app's assemblies name.
#pragma warning disable EF1001

using Examples.Adapters;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.EntityFrameworkCore.Design.Internal;
using Microsoft.EntityFrameworkCore.Migrations.Design;
using Microsoft.Extensions.DependencyInjection;

namespace Examples.Tests;

/// <summary>
/// <c>dotnet ef migrations add</c> over the app as it is: its snapshot written by 0.32.0's, its search's line in its migration by
/// hand. With nothing changed it writes an empty migration, as before; a context of the app's with no search writes no line.
/// </summary>
public sealed class MigrationsAddTests
{
    [Fact]
    public void An_app_with_its_search_line_by_hand_and_nothing_changed_gets_an_empty_migration()
    {
        var migration = Scaffold(new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql("Host=localhost").Options));

        Assert.DoesNotContain("EnableDeclaredSearch", migration, StringComparison.Ordinal);
        Assert.Contains("""
            protected override void Up(MigrationBuilder migrationBuilder)
                    {

                    }
            """.ReplaceLineEndings(), migration, StringComparison.Ordinal);
    }

    [Fact]
    public void A_context_with_no_search_gets_no_line()
    {
        var migration = Scaffold(new IdentityDb(new DbContextOptionsBuilder<IdentityDb>().UseNpgsql("Host=localhost").Options));

        Assert.Contains("CreateTable(", migration, StringComparison.Ordinal);
        Assert.DoesNotContain("EnableDeclaredSearch", migration, StringComparison.Ordinal);
    }

    private static string Scaffold(DbContext context)
    {
        using (context)
        {
            var adapters = typeof(AppDbContext).Assembly;
            using var services = (ServiceProvider)new DesignTimeServicesBuilder(adapters, adapters, new OperationReporter(null), []).Build(context);
            using var scope = services.CreateScope();
            // Levee's, named by the attribute its targets wrote into the app's adapters.
            Assert.Equal("SearchDiffer", scope.ServiceProvider.GetRequiredService<MigrationsScaffolderDependencies>().MigrationsModelDiffer.GetType().Name);
            return scope.ServiceProvider.GetRequiredService<IMigrationsScaffolder>().ScaffoldMigration("Probe", "Examples.Adapters", dryRun: true).MigrationCode;
        }
    }
}
