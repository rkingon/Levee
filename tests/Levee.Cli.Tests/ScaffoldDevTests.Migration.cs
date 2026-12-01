using System.Text.RegularExpressions;
using Npgsql;

namespace Levee.Cli.Tests;

/// <summary>
/// The trial's path: <c>dotnet levee dev</c> on a fresh scaffold makes Levee's schema and Oxbow's tables before the app has
/// a migration; the app's first migration, as the docs write it (<c>AddLeveeSchema()</c> and a table isolated by tenant),
/// is then applied by the next <c>dev</c> over what the first made, its container removed between them and its volume kept.
/// </summary>
public sealed partial class ScaffoldDevTests
{
    // dev twice: the first builds the solution cold and starts the Host; the second builds the migration and applies it.
    internal static Steps MigrationPlan() => new(Timeout, ("pack", TimeSpan.FromMinutes(4)), ("dev", TimeSpan.FromMinutes(12)),
        ("container removed", TimeSpan.FromMinutes(1)), ("dev again", TimeSpan.FromMinutes(8)));

    [Fact(Timeout = Timeout)]
    public async Task The_apps_first_migration_making_Levees_schema_applies_over_what_dev_made_before_it()
    {
        if (Docker() is { } why)
        {
            Assert.Skip($"dev provisions the app's database in Docker: {why}.");
        }
        var steps = MigrationPlan();
        var version = $"0.0.0-dev-{Guid.NewGuid():N}";
        var packages = Path.Combine(_dir, "packages");
        var pack = await Processes.DotnetAsync(RepoRoot(), ["pack", "Levee.slnx", "-c", Configuration, "--no-build", $"-p:Version={version}", "-o", packages, "-nologo", "-v:q", "-nodeReuse:false", "--disable-build-servers"], steps.Next("pack"), Ct);
        Assert.True(pack.Code == 0, pack.Output);
        // A Tool, which dev runs as the owner to migrate: the scaffold's way to apply a migration without dotnet ef.
        await Levee(_dir, "new", _name, "--tool", "--package-source", packages, "--no-build");
        var app = Path.Combine(_dir, _name);
        var scaffolded = global::Levee.Cli.Cli.Version;
        await Edit(Path.Combine(app, "Directory.Packages.props"), $"Version=\"{scaffolded}\"", $"Version=\"{version}\"");
        var machine = Environment.GetEnvironmentVariable("NUGET_PACKAGES") ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".nuget", "packages");
        await Edit(Path.Combine(app, "nuget.config"), "<packageSources>", $"""
            <config><add key="globalPackagesFolder" value="{Path.Combine(_dir, "restored")}" /></config>
              <fallbackPackageFolders><add key="machine" value="{machine}" /></fallbackPackageFolders>
              <packageSources>
            """);

        var first = await DevUntilListening(app, steps.Next("dev"));
        Assert.Matches(@"migrated \(Levee's schema made, Oxbow's tables installed, no migrations yet, app and jobs granted\)", first);

        var migrations = Directory.CreateDirectory(Path.Combine(app, "src", $"{_name}.Adapters", "Migrations")).FullName;
        await File.WriteAllTextAsync(Path.Combine(migrations, "20261130000000_Notes.cs"), $$"""
            using Levee.EntityFrameworkCore;
            using Microsoft.EntityFrameworkCore.Infrastructure;
            using Microsoft.EntityFrameworkCore.Migrations;

            #nullable disable

            namespace {{_name}}.Adapters.Migrations
            {
                [DbContext(typeof(AppDbContext))]
                [Migration("20261130000000_Notes")]
                public partial class Notes : Migration
                {
                    protected override void Up(MigrationBuilder migrationBuilder)
                    {
                        migrationBuilder.AddLeveeSchema();
                        migrationBuilder.CreateTable(
                            name: "notes",
                            columns: table => new
                            {
                                Id = table.Column<Guid>(type: "uuid", nullable: false),
                                Tenant = table.Column<string>(type: "text", nullable: false),
                                Text = table.Column<string>(type: "text", nullable: false)
                            },
                            constraints: table => table.PrimaryKey("PK_notes", x => x.Id));
                        migrationBuilder.EnableScopeIsolation("notes", "Tenant");
                    }
                }
            }

            """, Ct);

        // As Docker Desktop's delete leaves it: the volume of the same name is no container.
        var removed = await Processes.RunAsync(new System.Diagnostics.ProcessStartInfo("docker", ["rm", "--force", DevDatabase.For(_name).Container]), steps.Next("container removed"), Ct);
        Assert.True(removed.Code == 0, removed.Output);

        var again = await DevUntilListening(app, steps.Next("dev again"));
        Assert.Matches(@", made, migrated \(Oxbow's tables up to date, 1 migration applied, app and jobs granted\)", again);
        Assert.DoesNotContain("no policy", again, StringComparison.Ordinal);
        var port = int.Parse(Regex.Match(again, @"on 127\.0\.0\.1:(\d+)").Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
        await using var owner = new NpgsqlConnection(DevDatabase.Connection(DevDatabase.For(_name), port));
        await owner.OpenAsync(Ct);
        await using var read = new NpgsqlCommand("""
            select (select string_agg("MigrationId", ',') from "__EFMigrationsHistory")
              || ' ' || (select count(*) from pg_policy where polrelid = 'public.notes'::regclass and polname = 'levee_scope')
              || ' ' || has_table_privilege('app', 'public.notes', 'insert')
            """, owner);
        Assert.Equal("20261130000000_Notes 1 true", await read.ExecuteScalarAsync(Ct));
    }

    /// <summary>dev, run until its processes listen, then stopped: everything it said.</summary>
    private async Task<string> DevUntilListening(string app, TimeSpan limit)
    {
        var said = new Said();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var running = global::Levee.Cli.Cli.RunAsync(["dev"], said, said, app, ct: stop.Token);
        try
        {
            await UntilListening(running, said, limit);
            return said.Text;
        }
        finally
        {
            await stop.CancelAsync();
            await running;
        }
    }
}
