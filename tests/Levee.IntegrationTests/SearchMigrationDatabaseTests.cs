using Levee.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Npgsql;

namespace Levee.IntegrationTests;

internal sealed class TwiceRows(DbContextOptions<TwiceRows> options) : RefusedDb(options, Table)
{
    public const string Table = "twice";
}

internal sealed class RolledBackRows(DbContextOptions<RolledBackRows> options) : RefusedDb(options, Table)
{
    public const string Table = "rolled_back";
}

/// <summary>The rolled-back table as the migration rolled back declared it: its holder searched too.</summary>
internal sealed class RolledBackHeldRows(DbContextOptions<RolledBackHeldRows> options) : DbContext(options)
{
    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder) => configurationBuilder.AddLeveeConventions();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.AddLeveeAudit();
        modelBuilder.Entity<RefusedRow>(e =>
        {
            e.ToTable(RolledBackRows.Table);
            e.HasKey(r => r.Id);
            e.HasSearch(s => s.Words(r => r.Name, r => r.Holder));
        });
    }
}

internal sealed class DroppedRows(DbContextOptions<DroppedRows> options) : RefusedDb(options, Table)
{
    public const string Table = "dropped";
}

/// <summary>
/// What the line dotnet ef writes does on a database: run twice in one migration (EF's, and the author's own beside it), and
/// what a Down that drops what a search reads leaves, which no line of Down's changes.
/// </summary>
public sealed class SearchMigrationDatabaseTests(OwnPostgresFixture postgres) : IClassFixture<OwnPostgresFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static IModel ModelOf<TContext>()
        where TContext : DbContext
    {
        using var db = (TContext)Activator.CreateInstance(typeof(TContext), new DbContextOptionsBuilder<TContext>().UseNpgsql("Host=localhost").Options)!;
        return db.GetService<IDesignTimeModel>().Model;
    }

    private static string Table(string name) =>
        $"""create table {name} ("Id" uuid primary key, "Tenant" text not null, "Holder" text, "Name" text not null);""";

    [Fact]
    public async Task The_line_twice_in_one_migration_installs_one_generation_that_answers()
    {
        var tenant = $"t{Guid.CreateVersion7():N}";
        await postgres.ExecuteAsync($"""
            {Table(TwiceRows.Table)}
            {LeveeSchema.Isolation(TwiceRows.Table, "Tenant")}
            insert into {TwiceRows.Table} values ('{Guid.CreateVersion7()}', '{tenant}', null, 'Twicefound Row');
            {LeveeSchema.DeclaredSearch(ModelOf<TwiceRows>())}
            {LeveeSchema.DeclaredSearch(ModelOf<TwiceRows>())}
            {LeveeSchema.Grants("app")}
            """);

        Assert.Equal("ready", await postgres.TextAsync($"select string_agg(state, ',') from levee_search_index where relation = '{TwiceRows.Table}'::regclass"));
        Assert.Equal(1, await HitsAsync(TwiceRows.Table, tenant, "twicefound"));
    }

    [Fact]
    public async Task A_table_made_in_the_migration_without_its_isolation_is_refused_naming_where_it_goes()
    {
        await postgres.ExecuteAsync(Table("unisolated"));

        var refused = await Assert.ThrowsAsync<PostgresException>(() => postgres.ExecuteAsync(LeveeSchema.DeclaredSearch(ModelOf<UnisolatedRows>())));

        Assert.Equal("unisolated has no isolation, and Levee's search installs only on a table one scope's alone: its isolation goes above "
            + "EnableDeclaredSearch(TargetModel) in the migration", refused.MessageText);
        Assert.Equal("Fix: above migrationBuilder.EnableDeclaredSearch(TargetModel), migrationBuilder.EnableDeclaredIsolation(TargetModel) where its mapping "
            + "declares HasScopeIsolation, or migrationBuilder.EnableScopeIsolation(\"unisolated\", \"<YourScopeColumn>\").", refused.Hint);
    }

    /// <summary>
    /// A Down dropping a column the search reads runs, as before; the generation left reads it, so a write to the table fails,
    /// naming the column, until the search is installed again as the model before declares it.
    /// </summary>
    [Fact]
    public async Task A_Down_dropping_a_searched_column_runs_and_the_table_is_written_again_once_its_search_is_installed_again()
    {
        var tenant = $"t{Guid.CreateVersion7():N}";
        await postgres.ExecuteAsync($"""
            {Table(RolledBackRows.Table)}
            {LeveeSchema.Isolation(RolledBackRows.Table, "Tenant")}
            {LeveeSchema.DeclaredSearch(ModelOf<RolledBackHeldRows>())}
            {LeveeSchema.Grants("app")}
            """);

        await postgres.ExecuteAsync($"""alter table {RolledBackRows.Table} drop column "Holder";""");
        var write = $"insert into {RolledBackRows.Table} values ('{Guid.CreateVersion7()}', '{tenant}', 'Rolledback Row')";
        var refused = await Assert.ThrowsAsync<PostgresException>(() => postgres.ExecuteAsync(write));
        Assert.Contains("Holder", refused.MessageText, StringComparison.Ordinal);

        await postgres.ExecuteAsync(LeveeSchema.DeclaredSearch(ModelOf<RolledBackRows>()));
        await postgres.ExecuteAsync(write);
        Assert.Equal(1, await HitsAsync(RolledBackRows.Table, tenant, "rolledback"));
    }

    /// <summary>
    /// A Down dropping a searched table runs, as before, its triggers going with it; its generation's registry row and tables of
    /// words stay until the next installation of any search, which drops every one whose table is gone.
    /// </summary>
    [Fact]
    public async Task A_Down_dropping_a_searched_table_runs_and_the_next_installation_drops_what_its_search_kept()
    {
        await postgres.ExecuteAsync($"""
            {Table(DroppedRows.Table)}
            {LeveeSchema.Isolation(DroppedRows.Table, "Tenant")}
            {LeveeSchema.DeclaredSearch(ModelOf<DroppedRows>())}
            """);
        var generation = await postgres.TextAsync($"select id::text from levee_search_index where relation = '{DroppedRows.Table}'::regclass");

        await postgres.ExecuteAsync($"drop table {DroppedRows.Table};");
        Assert.Equal(1, await postgres.CountAsync($"select count(*) from levee_search_index where id = {generation}"));
        Assert.Equal(1, await postgres.CountAsync($"select count(*) from pg_class where relname = 'levee_search_{generation}_words'"));

        await postgres.ExecuteAsync(LeveeSchema.DeclaredSearch(ModelOf<UnsearchingDb>()));
        Assert.Equal(0, await postgres.CountAsync($"select count(*) from levee_search_index where id = {generation}"));
        Assert.Equal(0, await postgres.CountAsync($"select count(*) from pg_class where relname = 'levee_search_{generation}_words'"));
    }

    private async Task<long> HitsAsync(string table, string scope, string text)
    {
        await using var app = new NpgsqlConnection(postgres.App);
        await app.OpenAsync(Ct);
        await using var tx = await app.BeginTransactionAsync(Ct);
        await using var set = new NpgsqlCommand("select set_config('levee.scope', $1, true)", app, tx);
        set.Parameters.AddWithValue(scope);
        await set.ExecuteNonQueryAsync(Ct);
        await using var search = new NpgsqlCommand($"select count(*) from public.levee_search('{table}', $1, 1000)", app, tx);
        search.Parameters.AddWithValue(text);
        return (long)(await search.ExecuteScalarAsync(Ct))!;
    }
}

internal sealed class UnisolatedRows(DbContextOptions<UnisolatedRows> options) : RefusedDb(options, "unisolated");

/// <summary>A model declaring no search: its line only drops what's left of tables gone.</summary>
internal sealed class UnsearchingDb(DbContextOptions<UnsearchingDb> options) : DbContext(options)
{
    protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.AddLeveeAudit();
}
