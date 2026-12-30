using System.Data.Common;
using Levee.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;

namespace Levee.IntegrationTests;

internal sealed class StepUuid
{
    public Guid Id { get; init; }

    public required string Tenant { get; init; }

    public required string Name { get; init; }

    public bool Kept { get; init; }
}

internal sealed class StepText
{
    public required string Id { get; init; }

    public required string Tenant { get; init; }

    public required string Name { get; init; }

    public bool Kept { get; init; }
}

internal sealed class StepSmallint
{
    public short Id { get; init; }

    public required string Tenant { get; init; }

    public required string Name { get; init; }

    public bool Kept { get; init; }
}

internal sealed class StepInteger
{
    public int Id { get; init; }

    public required string Tenant { get; init; }

    public required string Name { get; init; }

    public bool Kept { get; init; }
}

internal sealed class StepBigint
{
    public long Id { get; init; }

    public required string Tenant { get; init; }

    public required string Name { get; init; }

    public bool Kept { get; init; }
}

internal readonly record struct StepId(long Value);

internal sealed class StepConverted
{
    public StepId Id { get; init; }

    public required string Tenant { get; init; }

    public required string Name { get; init; }

    public bool Kept { get; init; }
}

/// <summary>One searched table of each key type a search reads, every row one tenant's, its key made from a row's number.</summary>
internal sealed class SearchStepDb(DbContextOptions<SearchStepDb> options) : DbContext(options)
{
    public static readonly string[] Tables = ["step_uuid", "step_text", "step_smallint", "step_integer", "step_bigint", "step_converted"];

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder) => configurationBuilder.AddLeveeConventions();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.AddLeveeAudit();
        modelBuilder.Entity<StepUuid>(e =>
        {
            e.ToTable("step_uuid");
            e.HasKey(x => x.Id);
            e.HasSearch(s => s.Words(x => x.Name));
        });
        modelBuilder.Entity<StepText>(e =>
        {
            e.ToTable("step_text");
            // Orders apart from ordinal: K000002 after k000001, where ordinal puts every upper case first.
            e.Property(x => x.Id).UseCollation("en-US-x-icu");
            e.HasKey(x => x.Id);
            e.HasSearch(s => s.Words(x => x.Name));
        });
        modelBuilder.Entity<StepSmallint>(e =>
        {
            e.ToTable("step_smallint");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedNever();
            e.HasSearch(s => s.Words(x => x.Name));
        });
        modelBuilder.Entity<StepInteger>(e =>
        {
            e.ToTable("step_integer");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedNever();
            e.HasSearch(s => s.Words(x => x.Name));
        });
        modelBuilder.Entity<StepBigint>(e =>
        {
            e.ToTable("step_bigint");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedNever();
            e.HasSearch(s => s.Words(x => x.Name));
        });
        modelBuilder.Entity<StepConverted>(e =>
        {
            e.ToTable("step_converted");
            e.Property(x => x.Id).HasConversion(id => id.Value, value => new StepId(value)).ValueGeneratedNever();
            e.HasKey(x => x.Id);
            e.HasSearch(s => s.Words(x => x.Name));
        });
    }
}

/// <summary>
/// A search whose filters keep few of its candidates reads on past the first thousand, a step at a time, until its page is full
/// or its candidates run out: as the app's least-privilege role, every key type, ties falling by the highest key across a step's
/// edge, and nothing of another tenant's.
/// </summary>
public sealed class SearchStepTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly SemaphoreSlim Made = new(1, 1);

    private static string? _app;

    private static readonly Dictionary<string, int> Next = [];

    private async Task<string> AppAsync()
    {
        await Made.WaitAsync(Ct);
        try
        {
            if (_app is null)
            {
                var name = $"step_{Guid.CreateVersion7():N}";
                var app = await postgres.DatabaseAsync(name);
                await using var db = new SearchStepDb(new DbContextOptionsBuilder<SearchStepDb>().UseNpgsql("Host=localhost").Options);
                await PostgresFixture.ExecuteOnAsync(new NpgsqlConnectionStringBuilder(postgres.Owner) { Database = name }.ConnectionString, $"""
                    {SearchTests.Migration(null, db)}
                    {string.Join("\n", SearchStepDb.Tables.Select(t => LeveeSchema.Isolation(t, "Tenant")))}
                    {LeveeSchema.DeclaredSearch(SearchProof.ModelOf<SearchStepDb>())}
                    {LeveeSchema.Grants("app")}
                    """);
                _app = app;
            }
            return _app;
        }
        finally
        {
            Made.Release();
        }
    }

    private static string NewTenant() => $"t{Guid.CreateVersion7():N}";

    /// <summary>Numbers of a run of keys of <paramref name="table"/> no other test's rows take, so keys made from them never meet.</summary>
    private static int Numbers(int count, string table = "step_uuid")
    {
        lock (Next)
        {
            var from = Next.GetValueOrDefault(table, 1);
            Next[table] = from + count;
            return from;
        }
    }

    /// <summary>A key made from its row's number <c>g</c>, ordered as <c>g</c> is in its column's own collation.</summary>
    private static string KeyOf(string table) => table switch
    {
        "step_uuid" => "lpad(to_hex(g), 32, '0')::uuid",
        // Upper and lower case taking turns: ordinal would put every upper case key first.
        "step_text" => "case when g % 2 = 0 then 'K' else 'k' end || lpad(g::text, 7, '0')",
        "step_bigint" => "g * 10000000000::bigint",
        _ => "g",
    };

    /// <summary>
    /// Rows <paramref name="from"/> to <paramref name="from"/> + <paramref name="count"/> - 1 of <paramref name="table"/>, all named
    /// alike, so their ranks tie and they're ordered by key alone; kept where <paramref name="kept"/> (SQL of <c>g</c>) says.
    /// </summary>
    private async Task RowsAsync(string table, string tenant, int from, int count, string kept, string name = "Ana Reyes")
    {
        await using var connection = new NpgsqlConnection(await AppAsync());
        await connection.OpenAsync(Ct);
        await using var tx = await connection.BeginTransactionAsync(Ct);
        await ScopeAsync(connection, tx, tenant);
        await using (var insert = new NpgsqlCommand(
            $"""insert into {table} ("Id", "Tenant", "Name", "Kept") select {KeyOf(table)}, $1, $2, {kept} from generate_series($3, $3 + $4 - 1) g""", connection, tx))
        {
            insert.Parameters.AddWithValue(tenant);
            insert.Parameters.AddWithValue(name);
            insert.Parameters.AddWithValue(from);
            insert.Parameters.AddWithValue(count);
            await insert.ExecuteNonQueryAsync(Ct);
        }
        await tx.CommitAsync(Ct);
    }

    private static async Task ScopeAsync(NpgsqlConnection connection, NpgsqlTransaction tx, string tenant)
    {
        await using var scope = new NpgsqlCommand("select set_config('levee.scope', $1, true)", connection, tx);
        scope.Parameters.AddWithValue(tenant);
        await scope.ExecuteNonQueryAsync(Ct);
    }

    /// <summary>As the app's role in <paramref name="tenant"/>'s scope (or, with <paramref name="platform"/>, every scope), read committed.</summary>
    private async Task<T> InScopeAsync<T>(string tenant, Func<SearchStepDb, Task<T>> work, bool platform = false, params IInterceptor[] interceptors)
    {
        await using var connection = new NpgsqlConnection(await AppAsync());
        await connection.OpenAsync(Ct);
        await using var tx = await connection.BeginTransactionAsync(System.Data.IsolationLevel.ReadCommitted, Ct);
        await using (var scope = new NpgsqlCommand("select set_config('levee.scope', $1, true), set_config('levee.platform', $2, true)", connection, tx))
        {
            scope.Parameters.AddWithValue(tenant);
            scope.Parameters.AddWithValue(platform ? "on" : "off");
            await scope.ExecuteNonQueryAsync(Ct);
        }
        await using var db = new SearchStepDb(new DbContextOptionsBuilder<SearchStepDb>().UseNpgsql(connection).AddInterceptors(interceptors).Options);
        await db.Database.UseTransactionAsync(tx, Ct);
        var result = await work(db);
        await tx.CommitAsync(Ct);
        return result;
    }

    /// <summary>The page by the table's own order, as the app's role reads it: every row ties, so the highest keys the filter keeps, first.</summary>
    private Task<List<string>> ExpectedAsync(string table, string tenant, int take, bool platform = false, string name = "Ana Reyes") => InScopeAsync(tenant, async db =>
    {
        await using var command = db.Database.GetDbConnection().CreateCommand();
        command.Transaction = db.Database.CurrentTransaction!.GetDbTransaction();
        command.CommandText = $"""select "Id"::text from {table} where "Kept" and "Name" = '{name}' order by "Id" desc limit {take}""";
        var keys = new List<string>();
        await using var reader = await command.ExecuteReaderAsync(Ct);
        while (await reader.ReadAsync(Ct))
        {
            keys.Add(reader.GetString(0));
        }
        return keys;
    }, platform);

    private static string Text(object key) => key switch
    {
        StepId id => id.Value.ToString(System.Globalization.CultureInfo.InvariantCulture),
        IFormattable f => f.ToString(null, System.Globalization.CultureInfo.InvariantCulture),
        _ => key.ToString()!,
    };

    private Task<(List<string> Keys, bool Truncated, int Steps)> SearchAsync(string table, string tenant, int take = 20, bool platform = false,
        CancellationToken? ct = null, Func<Task>? between = null, string text = "ana reyes")
    {
        var steps = new Steps(between);
        return InScopeAsync(tenant, async db =>
        {
            async Task<(List<string>, bool)> PageAsync<T>(IQueryable<T> set, Func<T, object> key)
                where T : class
            {
                var page = await set.Where(x => EF.Property<bool>(x, "Kept")).SearchAsync(text, take, ct ?? Ct);
                return ([.. page.Rows.Select(r => Text(key(r)))], page.Truncated);
            }
            var (keys, truncated) = table switch
            {
                "step_uuid" => await PageAsync(db.Set<StepUuid>(), r => r.Id),
                "step_text" => await PageAsync(db.Set<StepText>(), r => r.Id),
                "step_smallint" => await PageAsync(db.Set<StepSmallint>(), r => r.Id),
                "step_integer" => await PageAsync(db.Set<StepInteger>(), r => r.Id),
                "step_bigint" => await PageAsync(db.Set<StepBigint>(), r => r.Id),
                _ => await PageAsync(db.Set<StepConverted>(), r => r.Id),
            };
            return (keys, truncated, steps.Searched);
        }, platform, steps);
    }

    /// <summary>
    /// The trial's case and its mirror: 1,500 rows the filter drops and 10 it keeps, all named alike. With the kept rows' keys
    /// higher they're the first ten; with them lower, every one is past the first thousand, read in a second step.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_filter_dropping_the_first_thousand_finds_the_rows_it_keeps_past_them(bool keptHigher)
    {
        var tenant = NewTenant();
        var from = Numbers(1510);
        await RowsAsync("step_uuid", tenant, from, 1510, keptHigher ? $"g >= {from + 1500}" : $"g < {from + 10}");

        var (keys, truncated, steps) = await SearchAsync("step_uuid", tenant);

        Assert.Equal(await ExpectedAsync("step_uuid", tenant, 20), keys);
        Assert.Equal(10, keys.Count);
        Assert.False(truncated);
        // Fewer than a page kept of more than a thousand: the second step ranks past them, and finds no more.
        Assert.Equal(2, steps);
    }

    /// <summary>Rows kept on both sides of the first step's edge, every rank tied: none is lost or repeated there, in every key type's order.</summary>
    [Theory]
    [InlineData("step_uuid")]
    [InlineData("step_text")]
    [InlineData("step_smallint")]
    [InlineData("step_integer")]
    [InlineData("step_bigint")]
    [InlineData("step_converted")]
    public async Task Ties_across_a_steps_edge_fall_by_the_highest_key_with_none_lost_or_repeated(string table)
    {
        var tenant = NewTenant();
        var from = Numbers(1500, table);
        // By key, highest first: the 999th to the 1,002nd of the tenant's 1,500.
        var last = from + 1499;
        await RowsAsync(table, tenant, from, 1500, $"g between {last - 1001} and {last - 998}");

        var three = await SearchAsync(table, tenant, take: 3);
        var all = await SearchAsync(table, tenant);

        var expected = await ExpectedAsync(table, tenant, 20);
        Assert.Equal(4, expected.Count);
        Assert.Equal(expected.Take(3), three.Keys);
        Assert.False(three.Truncated);
        Assert.Equal(2, three.Steps);
        Assert.Equal(expected, all.Keys);
        Assert.False(all.Truncated);
    }

    [Fact]
    public async Task A_filter_keeping_one_row_finds_it_in_the_step_that_ranks_every_candidate()
    {
        var tenant = NewTenant();
        var from = Numbers(12_000);
        // The lowest key: the last of 12,000, past the first two steps.
        await RowsAsync("step_uuid", tenant, from, 12_000, $"g = {from}");

        var (keys, truncated, steps) = await SearchAsync("step_uuid", tenant);

        Assert.Equal(await ExpectedAsync("step_uuid", tenant, 20), keys);
        Assert.Single(keys);
        Assert.False(truncated);
        Assert.Equal(3, steps);
    }

    [Fact]
    public async Task A_filter_keeping_none_answers_an_empty_page_not_truncated_once_every_candidate_is_ranked()
    {
        var tenant = NewTenant();
        await RowsAsync("step_uuid", tenant, Numbers(1500), 1500, "false");

        var (keys, truncated, steps) = await SearchAsync("step_uuid", tenant);

        Assert.Empty(keys);
        Assert.False(truncated);
        Assert.Equal(2, steps);
    }

    /// <summary>
    /// Past the ceiling a search reads no further: of two rows kept, the 100,000th candidate is found and the 100,001st isn't, and a
    /// page short of its take says rows the filters keep may have been left out.
    /// </summary>
    [Fact]
    public async Task Past_the_ceiling_a_page_short_of_its_take_is_truncated()
    {
        var tenant = NewTenant();
        var from = Numbers(100_002);
        var last = from + 100_001;
        // The 100,000th by key, highest first, and the 100,001st: one inside the ceiling, one past it.
        await RowsAsync("step_uuid", tenant, from, 100_002, $"g in ({last - 99_999}, {last - 100_000})");

        var (keys, truncated, steps) = await SearchAsync("step_uuid", tenant);
        var one = await SearchAsync("step_uuid", tenant, take: 1);

        Assert.Equal(await ExpectedAsync("step_uuid", tenant, 1), keys);
        Assert.Equal((true, 3), (truncated, steps));
        // A page full by the ceiling is the first rows the filters keep, whatever lies past it.
        Assert.Equal(keys, one.Keys);
        Assert.Equal((false, 3), (one.Truncated, one.Steps));
    }

    [Fact]
    public async Task A_page_fills_across_two_steps_in_order()
    {
        var tenant = NewTenant();
        var from = Numbers(1500);
        var last = from + 1499;
        // Five kept among the first thousand, fifteen past them.
        await RowsAsync("step_uuid", tenant, from, 1500, $"g between {last - 504} and {last - 500} or g between {last - 1114} and {last - 1100}");

        var (keys, truncated, steps) = await SearchAsync("step_uuid", tenant);
        var page = await SearchAsync("step_uuid", tenant, take: 7);

        Assert.Equal(await ExpectedAsync("step_uuid", tenant, 20), keys);
        Assert.Equal(20, keys.Count);
        Assert.False(truncated);
        Assert.Equal(2, steps);
        Assert.Equal(keys.Take(7), page.Keys);
    }

    /// <summary>
    /// Another tenant's rows, more than the cap of them and every one kept, never appear and never change the page, its Truncated or
    /// its steps.
    /// </summary>
    [Fact]
    public async Task Another_tenants_rows_never_appear_nor_change_how_far_a_search_reads()
    {
        var (tenant, other) = (NewTenant(), NewTenant());
        await RowsAsync("step_uuid", tenant, Numbers(1500), 1500, "g % 500 = 7");
        var alone = await SearchAsync("step_uuid", tenant);
        await RowsAsync("step_uuid", other, Numbers(5000), 5000, "true");

        var beside = await SearchAsync("step_uuid", tenant);

        Assert.Equal(3, alone.Keys.Count);
        Assert.Equal(alone.Keys, beside.Keys);
        Assert.Equal((false, 2), (beside.Truncated, beside.Steps));
    }

    /// <summary>The platform, searching every scope, reads past the first thousand of them all to the rows its filters keep.</summary>
    [Fact]
    public async Task The_platform_reads_past_the_first_thousand_of_every_scope()
    {
        var (one, other) = (NewTenant(), NewTenant());
        // Each tenant's kept row has the lowest of its keys: both past the 1,600 the platform ranks first.
        var (first, second) = (Numbers(800), Numbers(800));
        await RowsAsync("step_uuid", one, first, 800, $"g = {first}", "Every Scope");
        await RowsAsync("step_uuid", other, second, 800, $"g = {second}", "Every Scope");

        var (keys, truncated, steps) = await SearchAsync("step_uuid", one, platform: true, text: "every scope");

        Assert.Equal(await ExpectedAsync("step_uuid", one, 20, platform: true, name: "Every Scope"), keys);
        Assert.Equal(2, keys.Count);
        Assert.Equal((false, 2), (truncated, steps));
    }

    [Fact]
    public async Task Cancelled_after_a_step_the_search_reads_no_further()
    {
        var tenant = NewTenant();
        await RowsAsync("step_uuid", tenant, Numbers(1500), 1500, "false");
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var steps = 0;

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => SearchAsync("step_uuid", tenant, ct: cancel.Token, between: () =>
        {
            steps++;
            cancel.Cancel();
            return Task.CompletedTask;
        }));

        Assert.Equal(1, steps);
    }

    /// <summary>
    /// Read committed, a write committed between two steps: the second step ranks afresh in its own snapshot, so the page is that
    /// snapshot's whole, never pieced from two: the row the first step kept, no longer kept, is left out, and a better one the write
    /// kept is found.
    /// </summary>
    [Fact]
    public async Task A_write_between_two_steps_gives_the_page_the_later_steps_snapshot()
    {
        var tenant = NewTenant();
        var from = Numbers(1500);
        var last = from + 1499;
        await RowsAsync("step_uuid", tenant, from, 1500, $"g = {last - 499} or g = {last - 1200}");
        var written = false;

        var (keys, truncated, _) = await SearchAsync("step_uuid", tenant, between: async () =>
        {
            if (written)
            {
                return;
            }
            written = true;
            await using var connection = new NpgsqlConnection(await AppAsync());
            await connection.OpenAsync(Ct);
            await using var tx = await connection.BeginTransactionAsync(Ct);
            await ScopeAsync(connection, tx, tenant);
            await using var write = new NpgsqlCommand(
                $"""update step_uuid set "Kept" = not "Kept" where "Id" in ({string.Join(", ", new[] { last, last - 499 }.Select(g => $"lpad(to_hex({g}), 32, '0')::uuid"))})""", connection, tx);
            await write.ExecuteNonQueryAsync(Ct);
            await tx.CommitAsync(Ct);
        });

        var expected = await ExpectedAsync("step_uuid", tenant, 20);
        Assert.Equal(expected, keys);
        Assert.Equal(2, keys.Count);
        Assert.Equal(UuidOf(last), keys[0]);
        Assert.False(truncated);
    }

    private static string UuidOf(int g) => Guid.Parse(g.ToString("x32", System.Globalization.CultureInfo.InvariantCulture)).ToString();

    /// <summary>Counts the search's steps, and runs <c>between</c> as each has answered.</summary>
    private sealed class Steps(Func<Task>? between) : DbCommandInterceptor
    {
        public int Searched { get; private set; }

        public override async ValueTask<DbDataReader> ReaderExecutedAsync(DbCommand command, CommandExecutedEventData eventData, DbDataReader result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("levee_search_", StringComparison.Ordinal))
            {
                Searched++;
                if (between is not null)
                {
                    await between();
                }
            }
            return result;
        }
    }
}
