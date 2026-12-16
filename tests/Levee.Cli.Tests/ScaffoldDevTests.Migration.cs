using System.Text.RegularExpressions;
using Npgsql;

namespace Levee.Cli.Tests;

/// <summary>
/// The trial's path, as an app scaffolded before 0.17.1 (which shipped no migration) takes it: <c>dotnet levee dev</c> makes
/// Levee's schema and Oxbow's tables before the app has a migration; the app's first migration, as the docs write it (<c>AddLeveeSchema()</c> and a table isolated by tenant),
/// is then applied by the next <c>dev</c> over what the first made, its container removed between them and its volume kept.
/// </summary>
public sealed partial class ScaffoldDevTests
{
    internal const int MigrationTimeout = 40 * 60_000;

    // dev twice: the first builds the solution cold and starts the Host; the second builds the migration and applies it.
    // Between them, the Tool by hand as dev runs it, and published.
    internal static Steps MigrationPlan() => new(MigrationTimeout, ("pack", TimeSpan.FromMinutes(4)), ("dev", TimeSpan.FromMinutes(12)),
        ("dev tool", TimeSpan.FromMinutes(2)), ("publish", TimeSpan.FromMinutes(3)), ("container removed", TimeSpan.FromMinutes(1)), ("dev again", TimeSpan.FromMinutes(8)));

    [Fact(Timeout = MigrationTimeout)]
    public async Task The_apps_first_migration_making_Levees_schema_applies_over_what_dev_made_before_it()
    {
        if (Docker() is { } why)
        {
            Assert.Skip($"dev provisions the app's database in Docker: {why}.");
        }
        var steps = MigrationPlan();
        var (packages, version) = await LeveePackages.PackedAsync(steps.Next("pack"), Ct);
        // A Tool, which dev runs as the owner to migrate: the scaffold's way to apply a migration without dotnet ef.
        await Levee(_dir, "new", _name, "--tool", "--api-access", "--package-source", packages, "--no-build");
        var app = Path.Combine(_dir, _name);
        // Scaffolded with no migration, as before 0.17.1.
        Directory.Delete(Path.Combine(app, "src", $"{_name}.Adapters", "Migrations"), recursive: true);
        var scaffolded = global::Levee.Cli.Cli.Version;
        await Edit(Path.Combine(app, "Directory.Packages.props"), $"Version=\"{scaffolded}\"", $"Version=\"{version}\"");
        await RestoreApart(app);
        // The Tool's own Development settings, which it reads wherever it runs from: what it registers in development lives there.
        var tool = Path.Combine(app, "src", $"{_name}.Tool");
        await File.WriteAllTextAsync(Path.Combine(tool, "appsettings.Development.json"), """{ "Probe": "the Tool's own" }""", Ct);
        await Edit(Path.Combine(tool, "Program.cs"), "await using var owner =", """
            Console.WriteLine($"probe: {builder.Configuration["Probe"]}");
            if (args is ["probe", ..])
            {
                Console.WriteLine($"given: {string.Join('|', args)}");
                return;
            }
            await using var owner =
            """);

        var first = await DevUntilListening(app, steps.Next("dev"));
        Assert.Matches(@"migrated \(Levee's schema made, no migrations yet, Levee's module api_access installed by its Tool, granted by its Tool\)", first);
        // Read under dev, and what it writes shown as it runs.
        Assert.Contains("Tool | probe: the Tool's own", first, StringComparison.Ordinal);
        Assert.Contains("Its owner is postgres, password levee; dotnet levee dev tool -- <args> runs", first, StringComparison.Ordinal);

        // By hand, as dev runs it, given what follows --.
        var byHand = new Said();
        using (var limit = new CancellationTokenSource(steps.Next("dev tool")))
        using (var stop = CancellationTokenSource.CreateLinkedTokenSource(Ct, limit.Token))
        {
            Assert.Equal(0, await global::Levee.Cli.Cli.RunAsync(["dev", "tool", "--", "probe", "a b"], byHand, byHand, app, ct: stop.Token));
        }
        Assert.Contains("probe: the Tool's own", byHand.Text, StringComparison.Ordinal);
        Assert.Contains("given: probe|a b", byHand.Text, StringComparison.Ordinal);

        // Published, and run from anywhere else: its settings are beside it. By its real path, as dev restored it: a restore
        // through a link (macOS's /var) keys the project apart and drops what its references bring.
        var published = Path.Combine(_dir, "published");
        var real = Check.RealPath(tool);
        var publish = await Processes.DotnetAsync(real, ["publish", real, "-o", published, "-nologo", "-v:q", .. Child.NoBuildServers], steps.Next("publish"), Ct);
        Assert.True(publish.Code == 0, publish.Output);
        var run = new System.Diagnostics.ProcessStartInfo("dotnet", [Path.Combine(published, $"{_name}.Tool.dll"), "probe"]) { WorkingDirectory = _dir };
        run.Environment["DOTNET_ENVIRONMENT"] = "Development";
        var ran = await Processes.RunAsync(run, TimeSpan.FromMinutes(1), Ct);
        Assert.True(ran.Code == 0, ran.Output);
        Assert.Contains("probe: the Tool's own", ran.Output, StringComparison.Ordinal);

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

        // The app moves off its credential leads as sign-in.md says: an edit of its one declaration, the old ones retired. The Tool
        // writes what the Host composes with, so the Host starts on them.
        var stem = Regex.Match(NewApp.Leads(_name), "RegisteredClients = new\\(\"(\\w+)_\"\\)").Groups[1].Value;
        await Edit(Path.Combine(app, "src", $"{_name}.Contracts", $"{NewApp.Credentials(_name)}.cs"), NewApp.Leads(_name),
            $"new CredentialLeads {{ RegisteredClients = new(\"moved_\", \"{stem}_\"), ThirdPartyClients = new(\"movedc_\", \"{stem}c_\"), ApiKeys = new(\"movedk_\", \"{stem}k_\") }}");

        // As Docker Desktop's delete leaves it: the volume of the same name is no container.
        var removed = await Processes.RunAsync(new System.Diagnostics.ProcessStartInfo("docker", ["rm", "--force", Database.Container]), steps.Next("container removed"), Ct);
        Assert.True(removed.Code == 0, removed.Output);

        var again = await DevUntilListening(app, steps.Next("dev again"));
        // API access installed by the Tool as it migrates, before the leads it writes.
        Assert.Matches(@", made, migrated \(1 migration applied, Levee's module api_access installed by its Tool, granted by its Tool\)", again);
        Assert.DoesNotContain("no policy", again, StringComparison.Ordinal);
        var port = int.Parse(Regex.Match(again, @"on 127\.0\.0\.1:(\d+)").Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
        await using var owner = new NpgsqlConnection(DevDatabase.Connection(Database, port));
        await owner.OpenAsync(Ct);
        await using var read = new NpgsqlCommand("""
            select (select string_agg("MigrationId", ',') from "__EFMigrationsHistory")
              || ' ' || (select count(*) from pg_policy where polrelid = 'public.notes'::regclass and polname = 'levee_scope')
              || ' ' || has_table_privilege('app', 'public.notes', 'insert')
            """, owner);
        Assert.Equal("20261130000000_Notes 1 true", await read.ExecuteScalarAsync(Ct));
        await using var leads = new NpgsqlCommand("select string_agg(lead || case when issued then '' else ' retired' end, ', ' order by lead collate \"C\") from public.levee_credential_lead", owner);
        Assert.Equal($"{stem}_ retired, {stem}c_ retired, {stem}k_ retired, moved_, movedc_, movedk_", await leads.ExecuteScalarAsync(Ct));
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
