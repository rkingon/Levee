using Levee.EntityFrameworkCore;
using Levee.Generated;
using Levee.Oxbow;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;
using Sample.Adapters;

namespace Levee.IntegrationTests;

public sealed partial class ReleaseUpgradeTests
{
    private static readonly string Unmoved = PostgresChecks.ReadOnceNotInstalled.Format("public", "");

    /// <summary>
    /// 0.18's migration recorded without UpgradeLeveeSchema(): the Tool's grants, run over a 0.17.2 installation on the
    /// deploy, refuse it as the Host's start would, naming a new migration, so no Host rolls onto it; once one runs the
    /// upgrade, the grants run and a Host starts.
    /// </summary>
    [Fact]
    public async Task A_0_17_2_installation_its_upgrade_left_out_of_the_migration_starts_no_Host_until_a_new_one_runs_it()
    {
        var upgrades = Path.Combine(AppContext.BaseDirectory, "Upgrades", "0.17.2");
        var owner = await InstalledAsync("unmoved",
            await File.ReadAllTextAsync(Path.Combine(upgrades, "schema.sql"), Ct),
            await File.ReadAllTextAsync(Path.Combine(upgrades, "grants.sql"), Ct));
        await OwnerAsync(owner, PostgresFixture.OxbowUpgrade);
        var tool = await Assert.ThrowsAsync<PostgresException>(() => OwnerAsync(owner, PostgresFixture.Modules + "\n" + PostgresFixture.Grants));
        Assert.Equal(Unmoved, tool.MessageText);
        Assert.Null(tool.Hint);
        var app = AppOf(owner);

        Assert.Contains(Unmoved, await StartProblemsAsync(app));
        Assert.Contains("Fix: as the schema's owner, add a new migration (dotnet ef migrations add LeveeUpgrade) whose Up is "
            + "migrationBuilder.UpgradeLeveeSchema(), then run the Tool", Unmoved, StringComparison.Ordinal);
        using (var host = LeadsHost(app, null))
        {
            var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => host.StartAsync(Ct));
            Assert.Contains(Unmoved, refused.Message, StringComparison.Ordinal);
        }

        await OwnerAsync(owner, PostgresFixture.SchemaUpgrade);
        await OwnerAsync(owner, PostgresFixture.Modules + "\n" + PostgresFixture.Grants);

        Assert.Empty(await StartProblemsAsync(app));
    }

    /// <summary>
    /// An installation as 0.18.0's CLI printed it, and one this release makes: this release's Host starts on each, 0.18.0's
    /// once the owner's upgrade has run, which what the Tool runs on every deploy (no migration of Levee's) refuses without,
    /// since 0.25.0 reads a set of roles a member.
    /// </summary>
    [Theory]
    [InlineData("0.18.0")]
    [InlineData("fresh")]
    public async Task This_releases_Host_starts_on_an_installation_it_makes_and_on_one_0_18_0_made_once_upgraded(string made)
    {
        var printed = Path.Combine(AppContext.BaseDirectory, "Upgrades", made);
        var owner = made == "fresh"
            ? await InstalledAsync("guard_fresh", LeveeSchema.Create("public") + "\n" + OxbowSql.Create("public"), PostgresFixture.Grants)
            : await InstalledAsync("guard_made",
                await File.ReadAllTextAsync(Path.Combine(printed, "schema.sql"), Ct),
                await File.ReadAllTextAsync(Path.Combine(printed, "grants.sql"), Ct));
        if (made != "fresh")
        {
            await OwnerAsync(owner, PostgresFixture.OxbowUpgrade);
            var tool = await Assert.ThrowsAsync<PostgresException>(() => OwnerAsync(owner, PostgresFixture.Modules + "\n" + PostgresFixture.Grants));
            Assert.Equal(PostgresChecks.RoleSetsNotInstalled.Format("public", ""), tool.MessageText);
            await OwnerAsync(owner, PostgresFixture.SchemaUpgrade);
        }
        await OwnerAsync(owner, PostgresFixture.Modules + "\n" + PostgresFixture.Grants);

        var app = AppOf(owner);
        Assert.Empty(await StartProblemsAsync(app));
        using var host = LeadsHost(app, null);
        await host.StartAsync(Ct);
        await host.StopAsync(Ct);
    }

    /// <summary>
    /// Levee in a schema of the app's, a Host composing no module: the probe asks the runtime role, which isn't granted the
    /// upgrade's function, only whether it's there, and the Fix names that schema, the Tool's grants refusing it the same. A
    /// schema from before 0.15.0 is told the upgrade once, by its own refusal at the start.
    /// </summary>
    [Fact]
    public async Task A_named_schema_without_the_upgrade_is_refused_with_its_own_fix_as_the_runtime_role_and_starts_once_upgraded()
    {
        var name = $"release_guard_named_{Guid.CreateVersion7():N}";
        await postgres.ExecuteAsync($"create database {name}");
        var owner = new NpgsqlConnectionStringBuilder(postgres.Owner) { Database = name }.ConnectionString;
        await OwnerAsync(owner, "create schema guard_named;\n" + LeveeSchema.Create("guard_named") + LeveeSchema.Grants("app", "guard_named"));
        var app = AppOf(owner);
        Assert.Equal(false, await OwnerScalarAsync(owner, "select has_function_privilege('app', 'guard_named.levee_policies_read_once()', 'execute')"));
        await OwnerAsync(owner, "drop function guard_named.levee_policies_read_once();");

        var refused = Assert.Single(await NamedProblemsAsync(app));
        Assert.Equal(PostgresChecks.ReadOnceNotInstalled.Format("guard_named", "\"guard_named\""), refused);
        Assert.Contains("migrationBuilder.UpgradeLeveeSchema(\"guard_named\")", refused, StringComparison.Ordinal);
        var tool = await Assert.ThrowsAsync<PostgresException>(() => OwnerAsync(owner, LeveeSchema.Grants("app", "guard_named")));
        Assert.Equal(refused, tool.MessageText);
        Assert.Null(tool.Hint);

        await OwnerAsync(owner, "drop function guard_named.levee_keys_exact();");
        var before = await NamedProblemsAsync(app);
        Assert.Contains(PostgresChecks.KeysNotInstalled.Format("guard_named"), before);
        Assert.DoesNotContain(before, p => p.Contains("levee_policies_read_once", StringComparison.Ordinal));
        await OwnerAsync(owner, LeveeSchema.Grants("app", "guard_named"));

        await OwnerAsync(owner, LeveeSchema.Upgrade("guard_named") + LeveeSchema.Grants("app", "guard_named"));
        Assert.Empty(await NamedProblemsAsync(app));
    }

    private static async Task<IReadOnlyList<string>> StartProblemsAsync(string app)
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration["Sample:BannedWords"] = "none";
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(app));
        builder.Services.AddDbContext<SampleDbContext>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));
        builder.Services.AddLeveeOperations(builder.Configuration);
        // An app that ends no partition: one that does starts only on a Levee schema that can end one, which some of these never reach.
        builder.Services.AddSingleton(new OperationCatalog(LeveeComposition.Catalog.All.Where(o => !o.EndsPartition)));
        builder.Services.AddLeveePostgres<SampleDbContext>();
        builder.Services.AddLeveeOxbow(null);
        using var host = builder.Build();
        await using var scope = host.Services.CreateAsyncScope();
        return await new IsolationAtStart<SampleDbContext>().ProblemsAsync(scope.ServiceProvider, Ct);
    }

    private static async Task<IReadOnlyList<string>> NamedProblemsAsync(string app)
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Services.AddDbContext<GuardNamedDb>(o => o.UseNpgsql(app));
        builder.Services.AddLeveePostgres<GuardNamedDb>();
        using var host = builder.Build();
        await using var scope = host.Services.CreateAsyncScope();
        return await new IsolationAtStart<GuardNamedDb>().ProblemsAsync(scope.ServiceProvider, Ct);
    }
}

/// <summary>Nothing of the app's but Levee's audit, in a schema of its own.</summary>
internal sealed class GuardNamedDb(DbContextOptions<GuardNamedDb> options) : DbContext(options)
{
    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder) => configurationBuilder.AddLeveeConventions();

    protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.AddLeveeAudit("guard_named");
}
