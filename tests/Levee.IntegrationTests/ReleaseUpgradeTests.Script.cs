using Levee.EntityFrameworkCore;
using Levee.Oxbow;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;

namespace Levee.IntegrationTests;

/// <summary>
/// An app's migrations as <c>dotnet ef migrations script --idempotent</c> prints them, where each migration's SQL runs inside
/// PL/pgSQL guarded by the history: every policy Levee writes (the docs' Examples app's own migrations hold the rest), and
/// the upgrade to this release with the leads the owner keeps, over a fresh database and a populated 0.14.0 installation.
/// </summary>
public sealed partial class ReleaseUpgradeTests
{
    private const string AppInstalled = "20261201000000_Install";

    /// <summary>The app's first migration as the docs write it, with each isolation the Examples app's migrations don't run.</summary>
    [DbContext(typeof(KeptLeadsDb))]
    [Migration(AppInstalled)]
    private class Install : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddLeveeSchema();
            migrationBuilder.Sql(LeveeJobsSchema.Create());
            migrationBuilder.CreateTable("script_connections", table => new
            {
                Id = table.Column<Guid>(type: "uuid"),
                Tenant = table.Column<string>(type: "text"),
            }, constraints: table => table.PrimaryKey("PK_script_connections", x => x.Id));
            migrationBuilder.EnableScopePartitionIsolation("script_connections", "Tenant");
            migrationBuilder.CreateTable("script_projects", table => new
            {
                Id = table.Column<string>(type: "text"),
                OrganizationId = table.Column<string>(type: "text"),
            }, constraints: table => table.PrimaryKey("PK_script_projects", x => x.Id));
            migrationBuilder.EnableScopePartitionReadOnly("script_projects", "Id");
            migrationBuilder.CreateTable("script_members", table => new
            {
                Id = table.Column<Guid>(type: "uuid"),
                OrganizationId = table.Column<string>(type: "text"),
            }, constraints: table => table.PrimaryKey("PK_script_members", x => x.Id));
            migrationBuilder.EnableScopeParentIsolation("script_members", "OrganizationId");
            migrationBuilder.EnableScopeParents("script_projects", "Id", "OrganizationId");
            migrationBuilder.CreateTable("script_staff", table => new
            {
                Id = table.Column<Guid>(type: "uuid"),
            }, constraints: table => table.PrimaryKey("PK_script_staff", x => x.Id));
            migrationBuilder.EnablePlatformOnly("script_staff");
        }
    }

    /// <summary>The upgrade to this release, as docs/deploying.md's From 0.14 to 0.15 writes it: the leads 0.14 issued under kept retired.</summary>
    [DbContext(typeof(KeptLeadsDb))]
    [Migration("20261213120000_CredentialLeads")]
    private sealed class KeptLeads : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.UpgradeLeveeSchema();
            migrationBuilder.Sql(LeveeSchema.CredentialLeads(new CredentialLeads { RegisteredClients = new("acme_", "lvs_"), ApiKeys = new("acmek_", "lvk_") }));
        }
    }

    [DbContext(typeof(DroppedLeadsDb))]
    [Migration(AppInstalled)]
    private sealed class DroppedLeadsInstall : Install;

    /// <summary>The same upgrade with only the app's own leads: on a database holding credentials under 0.14's, refused.</summary>
    [DbContext(typeof(DroppedLeadsDb))]
    [Migration("20261213120000_CredentialLeads")]
    private sealed class DroppedLeads : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.UpgradeLeveeSchema();
            migrationBuilder.Sql(LeveeSchema.CredentialLeads(new CredentialLeads { RegisteredClients = new("acme_"), ApiKeys = new("acmek_") }));
        }
    }

    private sealed class KeptLeadsDb(DbContextOptions<KeptLeadsDb> options) : DbContext(options);

    private sealed class DroppedLeadsDb(DbContextOptions<DroppedLeadsDb> options) : DbContext(options);

    [Fact]
    public async Task The_idempotent_script_of_every_policy_Levee_writes_makes_a_fresh_database_and_changes_nothing_run_again()
    {
        var name = $"release_script_{Guid.CreateVersion7():N}";
        await postgres.ExecuteAsync($"create database {name}");
        var owner = new NpgsqlConnectionStringBuilder(postgres.Owner) { Database = name }.ConnectionString;
        var script = Script<KeptLeadsDb>(o => new(o));

        await OwnerAsync(owner, script);
        await OwnerAsync(owner, script);

        Assert.Equal(2L, await OwnerScalarAsync(owner, "select count(*) from \"__EFMigrationsHistory\""));
        Assert.Equal(4L, await OwnerScalarAsync(owner, "select count(*) from pg_class where relname like 'script\\_%' and relkind = 'r' and relforcerowsecurity"));
        Assert.Equal("api_key:acmek_:true api_key:lvk_:false registered_client:acme_:true registered_client:lvs_:false", await OwnerScalarAsync(owner, Leads));
    }

    /// <summary>
    /// A 0.14.0 installation holding a client under lvs_ and a key under lvk_, its app's first migration in the history: the
    /// script that drops those leads is refused whole, leaving the history as it was; the one that keeps them retired applies,
    /// and again.
    /// </summary>
    [Fact]
    public async Task The_idempotent_script_upgrades_a_populated_0_14_0_installation_once_its_leads_are_kept_and_refuses_one_dropping_them()
    {
        var upgrades = Path.Combine(AppContext.BaseDirectory, "Upgrades", "0.14.0");
        var owner = await InstalledAsync("script",
            await File.ReadAllTextAsync(Path.Combine(upgrades, "schema.sql"), Ct),
            await File.ReadAllTextAsync(Path.Combine(upgrades, "grants.sql"), Ct));
        await OwnerAsync(owner, $"""
            insert into levee_registered_client (id, client_id, hash, scope_key, access, issued_by)
              values (gen_random_uuid(), 'lvs_aaaaaaaaaaaaaaaa', sha256('s'::bytea), 'acme:live', array['integration'], 'ada');
            insert into levee_api_key (id, prefix, hash, scope_key, access, issued_by)
              values (gen_random_uuid(), 'bbbbbbbbbbbbbbbb', sha256('the-secret'::bytea), 'acme:live', array['integration'], 'ada');
            create table "__EFMigrationsHistory" ("MigrationId" character varying(150) primary key, "ProductVersion" character varying(32) not null);
            insert into "__EFMigrationsHistory" values ('{AppInstalled}', '10.0.0');
            """);

        var refused = await Assert.ThrowsAsync<PostgresException>(() => OwnerAsync(owner, Script<DroppedLeadsDb>(o => new(o))));
        Assert.Equal(PostgresErrorCodes.CheckViolation, refused.SqlState);
        Assert.Equal(1L, await OwnerScalarAsync(owner, "select count(*) from \"__EFMigrationsHistory\""));
        Assert.Equal(true, await OwnerScalarAsync(owner, "select to_regclass('levee_credential_lead') is null"));

        var kept = Script<KeptLeadsDb>(o => new(o));
        await OwnerAsync(owner, kept);
        await OwnerAsync(owner, kept);

        Assert.Equal(2L, await OwnerScalarAsync(owner, "select count(*) from \"__EFMigrationsHistory\""));
        Assert.Equal("api_key:acmek_:true api_key:lvk_:false registered_client:acme_:true registered_client:lvs_:false", await OwnerScalarAsync(owner, Leads));
        Assert.Equal("lvk_", await OwnerScalarAsync(owner, "select lead from levee_api_key"));
        Assert.Equal(0L, await OwnerScalarAsync(owner, "select count(*) from pg_class where relname like 'script\\_%'"));
    }

    private const string Leads = "select string_agg(kind || ':' || lead || ':' || issued, ' ' order by kind, lead) from levee_credential_lead";

    private static string Script<TContext>(Func<DbContextOptions<TContext>, TContext> context) where TContext : DbContext
    {
        using var db = context(new DbContextOptionsBuilder<TContext>().UseNpgsql("Host=localhost").Options);
        return db.GetService<IMigrator>().GenerateScript(options: MigrationsSqlGenerationOptions.Idempotent);
    }
}
