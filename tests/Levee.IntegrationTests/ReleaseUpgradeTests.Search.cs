using Levee.EntityFrameworkCore;
using Levee.Oxbow;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Npgsql;

namespace Levee.IntegrationTests;

public sealed partial class ReleaseUpgradeTests
{
    /// <summary>
    /// A 0.31.0 installation with rows already in a table, upgraded as a deploy upgrades it, then given the table's search by a
    /// migration: every row is found as the app's role, and the installation is what a fresh one given the same search is.
    /// </summary>
    [Fact]
    public async Task A_0_31_0_installation_with_rows_upgraded_and_given_a_search_finds_them_and_is_what_a_fresh_one_is()
    {
        string Tables()
        {
            using var db = new ContactsDb(new DbContextOptionsBuilder<ContactsDb>().UseNpgsql("Host=localhost").Options);
            return $"""
                {SearchTests.Migration(null, db)}
                {LeveeSchema.Isolation("contacts", "Tenant")}
                {LeveeSchema.Isolation("contact_cards", "Tenant")}
                """;
        }
        IModel model;
        using (var db = new ContactsDb(new DbContextOptionsBuilder<ContactsDb>().UseNpgsql("Host=localhost").Options))
        {
            model = db.GetService<IDesignTimeModel>().Model;
        }
        const string Rows = """
            begin;
            select set_config('levee.platform', 'on', true);
            insert into contacts ("Id", "Tenant", "Name", "Active") select gen_random_uuid(), 't' || (g % 3), 'Upgraded Person' || g, true from generate_series(1, 300) g;
            commit;
            """;
        var upgrades = Path.Combine(AppContext.BaseDirectory, "Upgrades", "0.31.0");
        var upgraded = await InstalledAsync("search",
            await File.ReadAllTextAsync(Path.Combine(upgrades, "schema.sql"), Ct),
            await File.ReadAllTextAsync(Path.Combine(upgrades, "grants.sql"), Ct));
        await OwnerAsync(upgraded, Tables() + PostgresFixture.Grants + Rows);
        await OwnerAsync(upgraded, PostgresFixture.SchemaUpgrade);
        await OwnerAsync(upgraded, OxbowSql.Create("public"));
        await OwnerAsync(upgraded, LeveeSchema.DeclaredSearch(model));
        await OwnerAsync(upgraded, LeveeSchema.FillSearch());
        await OwnerAsync(upgraded, PostgresFixture.Modules + "\n" + PostgresFixture.Grants);
        var fresh = await InstalledAsync("searchfresh", LeveeSchema.Create("public") + "\n" + OxbowSql.Create("public"), PostgresFixture.Modules + "\n" + PostgresFixture.Grants);
        await OwnerAsync(fresh, Tables() + Rows + LeveeSchema.DeclaredSearch(model) + LeveeSchema.FillSearch() + PostgresFixture.Grants);

        var app = new NpgsqlConnectionStringBuilder(postgres.App) { Database = new NpgsqlConnectionStringBuilder(upgraded).Database }.ConnectionString;
        await using (var connection = new NpgsqlConnection(app))
        {
            await connection.OpenAsync(Ct);
            await using var tx = await connection.BeginTransactionAsync(Ct);
            await using (var scope = new NpgsqlCommand("select set_config('levee.scope', 't1', true)", connection, tx))
            {
                await scope.ExecuteNonQueryAsync(Ct);
            }
            await using var search = new NpgsqlCommand("select count(*) from levee_search('contacts', 'upgraded', 1000)", connection, tx);
            Assert.Equal(100L, await search.ExecuteScalarAsync(Ct));
        }
        // Generations are numbered as each database made them: the catalogs are compared with their numbers taken out.
        static IEnumerable<string> Unnumbered(IEnumerable<string> lines) =>
            lines.Select(l => System.Text.RegularExpressions.Regex.Replace(l, @"levee_search_\d+_", "levee_search_N_"));
        var made = Unnumbered(await CatalogAsync(fresh)).ToHashSet(StringComparer.Ordinal);
        var brought = Unnumbered(await CatalogAsync(upgraded)).ToHashSet(StringComparer.Ordinal);
        Assert.Equal("", string.Join("\n", made.Except(brought)));
        Assert.Equal("", string.Join("\n", brought.Except(made)));
    }
}
