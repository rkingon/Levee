using Levee.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Npgsql;

namespace Levee.IntegrationTests;

internal sealed class AnalyzedRows(DbContextOptions<AnalyzedRows> options) : RefusedDb(options, Table)
{
    public const string Table = "analyzed";
}

/// <summary>The analyzed table declared again, its holder searched too: a new generation, filled beside the old one.</summary>
internal sealed class AnalyzedHeldRows(DbContextOptions<AnalyzedHeldRows> options) : DbContext(options)
{
    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder) => configurationBuilder.AddLeveeConventions();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.AddLeveeAudit();
        modelBuilder.Entity<RefusedRow>(e =>
        {
            e.ToTable(AnalyzedRows.Table);
            e.HasKey(r => r.Id);
            e.HasSearch(s => s.Words(r => r.Name, r => r.Holder));
        });
    }
}

/// <summary>
/// What a fill leaves the planner: every table of words it filled analyzed before its search is ready, so no write goes on
/// planning for the empty tables it began as, in a session open all along too.
/// </summary>
public sealed class SearchAnalyzeTests(OwnPostgresFixture postgres) : IClassFixture<OwnPostgresFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static IModel ModelOf<TContext>()
        where TContext : DbContext
    {
        using var db = (TContext)Activator.CreateInstance(typeof(TContext), new DbContextOptionsBuilder<TContext>().UseNpgsql("Host=localhost").Options)!;
        return db.GetService<IDesignTimeModel>().Model;
    }

    private static string SearchOf<TContext>()
        where TContext : DbContext
    {
        var sql = LeveeSchema.DeclaredSearch(ModelOf<TContext>());
        // Only the install: the reconciliation after it would drop every table this model doesn't declare.
        return sql[..sql.LastIndexOf("do $levee$", StringComparison.Ordinal)];
    }

    /// <summary>
    /// Each of <paramref name="table"/>'s search tables of ten pages or more whose statistics don't match them (never analyzed,
    /// its count off by more than a tenth, no column's statistics), as the owner reads them; empty where all do. A smaller one
    /// is left never analyzed, which the planner takes for ten pages.
    /// </summary>
    internal static async Task<string> UnanalyzedAsync(string owner, string table)
    {
        await using var connection = new NpgsqlConnection(owner);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand("""
            select coalesce(string_agg(format('%s: %s rows, reltuples %s, %s columns with statistics', c.relname, n.rows, c.reltuples, n.columns), '; ' order by c.relname), '')
            from levee_search_index i
            cross join unnest(array['keys', 'terms', 'words', 'loose']) t
            join pg_class c on c.oid = to_regclass('levee_search_' || i.id || '_' || t)
            cross join lateral (select (xpath('/row/n/text()', query_to_xml(format('select count(*) as n from %s', c.oid::regclass), false, true, '')))[1]::text::bigint as rows,
                                       (select count(*) from pg_stats s where s.schemaname = 'public' and s.tablename = c.relname) as columns) n
            where i.relation = to_regclass($1) and n.rows > 0 and pg_relation_size(c.oid) >= 10 * current_setting('block_size')::bigint and (c.reltuples < 0.9 * n.rows or c.reltuples > 1.1 * n.rows or n.columns = 0)
            """, connection);
        command.Parameters.AddWithValue(table);
        return (string)(await command.ExecuteScalarAsync(Ct))!;
    }

    private async Task TableAsync(int rows)
    {
        // A test that failed left its table: each starts from none.
        await DropAsync();
        await postgres.ExecuteAsync($"""
        create table {AnalyzedRows.Table} ("Id" uuid primary key, "Tenant" text not null, "Holder" text, "Name" text not null);
        {LeveeSchema.Isolation(AnalyzedRows.Table, "Tenant")}
        insert into {AnalyzedRows.Table} select gen_random_uuid(), 't' || (g % 7), 'holder' || (g % 500), 'Analyzed Person' || g || ' ' || md5(g::text) from generate_series(1, {rows}) g;
        """);
    }

    private Task DropAsync() => postgres.ExecuteAsync($"""
        do $$ begin
          if to_regclass('levee_search_index') is not null then
            perform levee_search_drop(id) from levee_search_index where relation = to_regclass('{AnalyzedRows.Table}');
          end if;
        end $$;
        drop table if exists {AnalyzedRows.Table};
        """);

    private Task<string> NewestAsync() =>
        postgres.TextAsync($"select max(id) from levee_search_index where relation = '{AnalyzedRows.Table}'::regclass");

    /// <summary>Autovacuum kept off the newest generation's tables, so only the fill analyzes them.</summary>
    private async Task QuietAsync()
    {
        var id = await NewestAsync();
        await postgres.ExecuteAsync(string.Concat(new[] { "keys", "terms", "words", "loose" }.Select(t => $"alter table levee_search_{id}_{t} set (autovacuum_enabled = off);")));
    }

    /// <summary>Those of the newest generation's tables that hold no row and were analyzed all the same.</summary>
    private async Task<string> EmptyAnalyzedAsync() => await postgres.TextAsync($"""
        select coalesce(string_agg(c.relname, ', ' order by c.relname), '') from pg_class c
        where c.relname ~ '^levee_search_{await NewestAsync()}_(keys|loose)$' and c.reltuples >= 0
        """);

    private Task<string> StatesAsync() =>
        postgres.TextAsync($"select string_agg(state, ',' order by id) from levee_search_index where relation = '{AnalyzedRows.Table}'::regclass");

    /// <summary>
    /// Every path that fills a generation leaves each of its tables analyzed, its statistics its size, before the search is
    /// ready: the Tool's fill of a table too large for its migration, a small table filled inside its migration, a new
    /// generation filled beside the one it replaces, and an upgrade's refill of words folded under another ICU.
    /// </summary>
    [Theory]
    [InlineData("filled after its migration", 12_000)]
    [InlineData("filled in its migration", 3_000)]
    [InlineData("filled beside the generation it replaces", 12_000)]
    [InlineData("filled again by an upgrade", 3_000)]
    public async Task Every_fill_leaves_its_tables_analyzed_their_statistics_their_size_before_its_search_is_ready(string path, int rows)
    {
        await TableAsync(rows);
        await postgres.ExecuteAsync(SearchOf<AnalyzedRows>());
        switch (path)
        {
            case "filled after its migration":
                Assert.Equal("filling", await StatesAsync());
                await QuietAsync();
                await postgres.ExecuteAsync(LeveeSchema.FillSearch());
                break;
            case "filled beside the generation it replaces":
                await postgres.ExecuteAsync(LeveeSchema.FillSearch());
                await postgres.ExecuteAsync(SearchOf<AnalyzedHeldRows>());
                Assert.Equal("ready,filling", await StatesAsync());
                await QuietAsync();
                await postgres.ExecuteAsync(LeveeSchema.FillSearch());
                break;
            case "filled again by an upgrade":
                await postgres.ExecuteAsync($"update levee_search_index set folding = '0.0' where relation = '{AnalyzedRows.Table}'::regclass");
                await postgres.ExecuteAsync(LeveeSchema.Upgrade());
                break;
        }

        Assert.Equal("ready", await StatesAsync());
        Assert.Equal("", await UnanalyzedAsync(postgres.Owner, AnalyzedRows.Table));
        // A words-only search keeps no identifier, and this fill dropped no word: tables a write would plan for as empty.
        Assert.Equal("", await EmptyAnalyzedAsync());
        await DropAsync();
    }

    /// <summary>
    /// A long fill analyzes as it goes: while the one row an open transaction holds keeps it filling, every other row filled,
    /// each table's statistics already count most of what it holds.
    /// </summary>
    [Fact]
    public async Task A_long_fill_analyzes_its_tables_as_they_grow_before_it_is_done()
    {
        await TableAsync(40_000);
        await postgres.ExecuteAsync(SearchOf<AnalyzedRows>());
        await QuietAsync();
        var held = await postgres.TextAsync($"""select "Id" from {AnalyzedRows.Table} where "Tenant" = 't1' order by "Id" desc limit 1""");
        await using var holder = new NpgsqlConnection(postgres.App);
        await holder.OpenAsync(Ct);
        await using var tx = await holder.BeginTransactionAsync(Ct);
        await using (var hold = new NpgsqlCommand($"""select set_config('levee.scope', 't1', true); select 1 from {AnalyzedRows.Table} where "Id" = '{held}' for update""", holder, tx))
        {
            await hold.ExecuteNonQueryAsync(Ct);
        }
        var filling = postgres.ExecuteAsync(LeveeSchema.FillSearch());
        var until = DateTime.UtcNow.AddSeconds(60);
        while (await postgres.CountAsync($"select count(*) from levee_search_index where relation = '{AnalyzedRows.Table}'::regclass and swept and passed = array['{held}']") == 0)
        {
            Assert.True(DateTime.UtcNow < until && !filling.IsCompleted,
                $"the fill never reached the held row ({(filling.IsFaulted ? filling.Exception!.InnerException!.Message : "still running")})");
            await Task.Delay(50, Ct);
        }
        var id = await NewestAsync();
        var behind = await postgres.TextAsync($"""
            select coalesce(string_agg(format('%s: %s rows, reltuples %s', c.relname, n.rows, c.reltuples), '; '), '') from pg_class c
            cross join lateral (select (xpath('/row/n/text()', query_to_xml(format('select count(*) as n from %s', c.oid::regclass), false, true, '')))[1]::text::bigint as rows) n
            where c.relname ~ '^levee_search_{id}_(terms|words)$' and c.reltuples < 0.4 * n.rows
            """);
        var state = await StatesAsync();
        await tx.CommitAsync(Ct);
        await filling;

        Assert.Equal("filling", state);
        Assert.Equal("", behind);
        Assert.Equal("ready", await StatesAsync());
        Assert.Equal("", await UnanalyzedAsync(postgres.Owner, AnalyzedRows.Table));
        await DropAsync();
    }

    /// <summary>
    /// A table searched from empty and loaded after: its fill had nothing to analyze, so the Tool's next fill analyzes what the
    /// load wrote, and where a table is locked against it (autovacuum, another analyze) it waits for none and does it next time.
    /// </summary>
    [Fact]
    public async Task A_table_loaded_after_its_search_is_analyzed_by_the_next_fill_which_waits_for_no_lock()
    {
        await TableAsync(0);
        await postgres.ExecuteAsync(SearchOf<AnalyzedRows>());
        Assert.Equal("ready", await StatesAsync());
        await QuietAsync();
        await postgres.ExecuteAsync($"""
            select set_config('levee.platform', 'on', false);
            insert into {AnalyzedRows.Table} select gen_random_uuid(), 't' || (g % 7), null, 'Loaded Person' || g || ' ' || md5(g::text) from generate_series(1, 5000) g;
            """);
        Assert.NotEqual("", await UnanalyzedAsync(postgres.Owner, AnalyzedRows.Table));
        var id = await NewestAsync();
        await using (var autovacuum = new NpgsqlConnection(postgres.Owner))
        {
            await autovacuum.OpenAsync(Ct);
            await using var tx = await autovacuum.BeginTransactionAsync(Ct);
            await using (var hold = new NpgsqlCommand($"lock table levee_search_{id}_terms in share update exclusive mode", autovacuum, tx))
            {
                await hold.ExecuteNonQueryAsync(Ct);
            }
            await postgres.ExecuteAsync(LeveeSchema.FillSearch()).WaitAsync(TimeSpan.FromSeconds(30), Ct);
            Assert.Contains($"levee_search_{id}_terms", await UnanalyzedAsync(postgres.Owner, AnalyzedRows.Table), StringComparison.Ordinal);
        }

        await postgres.ExecuteAsync(LeveeSchema.FillSearch());

        Assert.Equal("", await UnanalyzedAsync(postgres.Owner, AnalyzedRows.Table));
        await DropAsync();
    }

    /// <summary>
    /// A writer connected all along, whose writes while the tables were near empty left plans cached for them, finds each row's
    /// words through the tables' indexes once they're full: no table of words is scanned whole. Filled, or loaded by the app
    /// into a table searched from empty, with no fill to analyze it.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_session_that_wrote_while_the_tables_were_small_writes_through_their_indexes_once_they_are_full(bool loaded)
    {
        await TableAsync(loaded ? 84 : 12_000);
        await postgres.ExecuteAsync(SearchOf<AnalyzedRows>());
        await QuietAsync();
        var ids = (await postgres.TextAsync($"""select string_agg("Id"::text, ',') from (select "Id" from {AnalyzedRows.Table} where "Tenant" = 't1' order by "Id" limit 12) x""")).Split(',');
        await using var app = new NpgsqlConnection(postgres.App);
        await app.OpenAsync(Ct);
        async Task<string> RenameAsync(string id, string name)
        {
            await using var tx = await app.BeginTransactionAsync(Ct);
            await using (var scope = new NpgsqlCommand("select set_config('levee.scope', 't1', true)", app, tx))
            {
                await scope.ExecuteNonQueryAsync(Ct);
            }
            // The backend's counts, which a flush may not have reset since earlier transactions: the update's are the difference.
            async Task<Dictionary<string, (long Scans, long Rows)>> CountsAsync()
            {
                await using var counts = new NpgsqlCommand("""
                    select relname::text, coalesce(seq_scan, 0), coalesce(seq_tup_read, 0) + coalesce(idx_tup_fetch, 0)
                    from pg_stat_xact_user_tables where relname ~ '^levee_search_[0-9]+_(keys|terms|words)$' and pg_relation_size(relid) > 0
                    """, app, tx);
                await using var reader = await counts.ExecuteReaderAsync(Ct);
                var read = new Dictionary<string, (long, long)>(StringComparer.Ordinal);
                while (await reader.ReadAsync(Ct))
                {
                    read[reader.GetString(0)] = (reader.GetInt64(1), reader.GetInt64(2));
                }
                return read;
            }
            var before = await CountsAsync();
            await using (var write = new NpgsqlCommand($"""update {AnalyzedRows.Table} set "Name" = $1 where "Id" = $2::uuid""", app, tx))
            {
                write.Parameters.AddWithValue(name);
                write.Parameters.AddWithValue(id);
                Assert.Equal(1, await write.ExecuteNonQueryAsync(Ct));
            }
            var after = await CountsAsync();
            await tx.CommitAsync(Ct);
            return string.Join(", ", after.Select(a => (a.Key, Scans: a.Value.Scans - before.GetValueOrDefault(a.Key).Scans, Rows: a.Value.Rows - before.GetValueOrDefault(a.Key).Rows))
                .Where(a => a.Scans > 0 || a.Rows > 200).OrderBy(a => a.Key, StringComparer.Ordinal).Select(a => $"{a.Key} {a.Scans} scans, {a.Rows} rows read"));
        }
        // Past the five a cached plan is made generic after, while the tables hold only these rows' words.
        for (var i = 0; i < 10; i++)
        {
            await RenameAsync(ids[i], $"Early Writer{i} Nkemelu");
        }

        if (loaded)
        {
            await postgres.ExecuteAsync($"""
                select set_config('levee.platform', 'on', false);
                insert into {AnalyzedRows.Table} select gen_random_uuid(), 't' || (g % 7), null, 'Loaded Person' || g || ' ' || md5(g::text) from generate_series(1, 12000) g;
                """);
        }
        else
        {
            await postgres.ExecuteAsync(LeveeSchema.FillSearch());
        }

        Assert.Equal("ready", await StatesAsync());
        Assert.Equal("", await RenameAsync(ids[10], "Later Writer Abernathy"));
        Assert.Equal("", await RenameAsync(ids[11], "Latest Writer Okafor"));
        await DropAsync();
    }
}
