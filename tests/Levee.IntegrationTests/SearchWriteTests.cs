using Levee.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Npgsql;

namespace Levee.IntegrationTests;

/// <summary>
/// What Levee keeps of a searched table follows every write in the writer's own transaction: inserts, updates of its words,
/// its key or its scope, deletes and cascades, truncation, set-based and raw SQL; a personal value changed, cleared or deleted
/// leaves none of its words behind. Each read is the app's role's, directly, in its own scope.
/// </summary>
public sealed class SearchWriteTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly SemaphoreSlim Made = new(1, 1);

    private async Task TablesAsync()
    {
        await Made.WaitAsync(Ct);
        try
        {
            if (await postgres.CountAsync("select count(*) from pg_class where relname = 'contacts'") == 0)
            {
                await using var db = new ContactsDb(new DbContextOptionsBuilder<ContactsDb>().UseNpgsql(postgres.Owner).Options);
                await postgres.ExecuteAsync($"""
                    {SearchTests.Migration(null, db)}
                    {LeveeSchema.Isolation("contacts", "Tenant")}
                    {LeveeSchema.Isolation("contact_cards", "Tenant")}
                    create table contact_groups (id uuid primary key, tenant text not null);
                    {LeveeSchema.Isolation("contact_groups", "tenant")}
                    alter table contacts add column group_id uuid references contact_groups (id) on delete cascade;
                    {LeveeSchema.DeclaredSearch(db.GetService<IDesignTimeModel>().Model)}
                    """);
            }
        }
        finally
        {
            Made.Release();
        }
    }

    private static string NewTenant() => $"t{Guid.CreateVersion7():N}";

    /// <summary>One transaction as the app's role in <paramref name="tenant"/>'s scope: each statement in order, then commit.</summary>
    private async Task AppAsync(string tenant, params string[] statements)
    {
        await using var connection = new NpgsqlConnection(postgres.App);
        await connection.OpenAsync(Ct);
        await using var tx = await connection.BeginTransactionAsync(Ct);
        await using (var scope = new NpgsqlCommand("select set_config('levee.scope', $1, true)", connection, tx))
        {
            scope.Parameters.AddWithValue(tenant);
            await scope.ExecuteNonQueryAsync(Ct);
        }
        foreach (var statement in statements)
        {
            await using var command = new NpgsqlCommand(statement, connection, tx);
            await command.ExecuteNonQueryAsync(Ct);
        }
        await tx.CommitAsync(Ct);
    }

    /// <summary>The names <paramref name="text"/> finds, as the app's role in <paramref name="tenant"/>'s scope.</summary>
    private async Task<string> FoundAsync(string tenant, string text)
    {
        await using var connection = new NpgsqlConnection(postgres.App);
        await connection.OpenAsync(Ct);
        await using var tx = await connection.BeginTransactionAsync(Ct);
        await using (var scope = new NpgsqlCommand("select set_config('levee.scope', $1, true)", connection, tx))
        {
            scope.Parameters.AddWithValue(tenant);
            await scope.ExecuteNonQueryAsync(Ct);
        }
        await using var search = new NpgsqlCommand("""
            select coalesce(string_agg(c."Name", ', ' order by h.rank, c."Id"), '') from public.levee_search_uuid('contacts', $1, 1000) h
            join contacts c on c."Id" = h.key
            """, connection, tx);
        search.Parameters.AddWithValue(text);
        return (string)(await search.ExecuteScalarAsync(Ct))!;
    }

    /// <summary>How many of Levee's kept words of the table are <paramref name="term"/>, in any scope: read as the owner.</summary>
    private async Task<long> WordsAsync(string term) => await postgres.CountAsync($"""
        select count(*) from (
          select term from public.levee_search_{await GenerationAsync()}_words where term = $1
          union all select term from public.levee_search_{await GenerationAsync()}_terms where term = $1) x
        """, term);

    private async Task<long> GenerationAsync() => long.Parse(await postgres.TextAsync("select id from levee_search_index where relation = 'contacts'::regclass"), System.Globalization.CultureInfo.InvariantCulture);

    private static string Insert(Guid id, string tenant, string name, string? note = null, Guid? group = null) =>
        $"""insert into contacts ("Id", "Tenant", "Name", "Active", "Note", group_id) values ('{id}', '{tenant}', '{name}', true, {(note is null ? "null" : $"'{note}'")}, {(group is null ? "null" : $"'{group}'")})""";

    [Fact]
    public async Task An_update_of_its_words_its_key_or_its_scope_is_followed_and_one_of_nothing_searched_changes_nothing()
    {
        await TablesAsync();
        var (tenant, other) = (NewTenant(), NewTenant());
        var (id, moved) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        await AppAsync(tenant, Insert(id, tenant, "Quentin Blake"));

        await AppAsync(tenant, $"""update contacts set "Name" = 'Quincy Blake' where "Id" = '{id}'""");
        Assert.Equal("", await FoundAsync(tenant, "quentin"));
        Assert.Equal("Quincy Blake", await FoundAsync(tenant, "quincy"));

        await AppAsync(tenant, $"""update contacts set "Active" = false where "Id" = '{id}'""");
        Assert.Equal("Quincy Blake", await FoundAsync(tenant, "quincy"));

        await AppAsync(tenant, $"""update contacts set "Id" = '{moved}' where "Id" = '{id}'""");
        Assert.Equal("Quincy Blake", await FoundAsync(tenant, "quincy"));

        // Moved to another scope by the platform: found there, never here.
        await postgres.ExecuteAsync($"""update contacts set "Tenant" = '{other}' where "Id" = '{moved}'""");
        Assert.Equal("", await FoundAsync(tenant, "quincy"));
        Assert.Equal("Quincy Blake", await FoundAsync(other, "quincy"));
    }

    [Fact]
    public async Task A_scope_changed_only_in_case_moves_the_row_since_scopes_are_compared_byte_for_byte()
    {
        await TablesAsync();
        var tenant = NewTenant();
        var id = Guid.CreateVersion7();
        await AppAsync(tenant, Insert(id, tenant, "Odile Case"));

        await postgres.ExecuteAsync($"""update contacts set "Tenant" = upper("Tenant") where "Id" = '{id}'""");

        Assert.Equal("", await FoundAsync(tenant, "odile"));
        Assert.Equal("Odile Case", await FoundAsync(tenant.ToUpperInvariant(), "odile"));
    }

    [Fact]
    public async Task Deletes_cascades_set_based_writes_and_truncation_leave_nothing_found()
    {
        await TablesAsync();
        var tenant = NewTenant();
        var group = Guid.CreateVersion7();
        await AppAsync(tenant,
            $"insert into contact_groups (id, tenant) values ('{group}', '{tenant}')",
            Insert(Guid.CreateVersion7(), tenant, "Cascade Kimura", group: group),
            Insert(Guid.CreateVersion7(), tenant, "Deleted Kimura"),
            Insert(Guid.CreateVersion7(), tenant, "Bulk Kimura"),
            Insert(Guid.CreateVersion7(), tenant, "Bulk Kimura"));

        await AppAsync(tenant, $"""delete from contacts where "Name" = 'Deleted Kimura'""");
        await AppAsync(tenant, $"delete from contact_groups where id = '{group}'");
        await AppAsync(tenant, $"""update contacts set "Name" = 'Batch Kimura' where "Name" = 'Bulk Kimura'""");

        Assert.Equal("Batch Kimura, Batch Kimura", await FoundAsync(tenant, "kimura"));
        Assert.Equal(0, await WordsAsync("cascade"));
        Assert.Equal(0, await WordsAsync("deleted"));
        Assert.Equal(0, await WordsAsync("bulk"));
    }

    [Fact]
    public async Task Truncating_the_table_empties_what_is_kept_of_it()
    {
        await TablesAsync();
        var tenant = NewTenant();
        await AppAsync(tenant, $"""insert into contact_cards ("Id", "Tenant", "Name", "Archived") values ('{Guid.CreateVersion7()}', '{tenant}', 'Truncated Yoon', false)""");
        var generation = await postgres.TextAsync("select id from levee_search_index where relation = 'contact_cards'::regclass");

        await postgres.ExecuteAsync("truncate contact_cards");

        Assert.Equal(0, await postgres.CountAsync($"select (select count(*) from levee_search_{generation}_words) + (select count(*) from levee_search_{generation}_terms)"));
    }

    /// <summary>An app's own trigger rewriting the row in the same statement: what's kept is what was stored, not what was sent.</summary>
    [Fact]
    public async Task What_an_apps_own_trigger_stores_is_what_is_kept_not_what_the_statement_sent()
    {
        await TablesAsync();
        var tenant = NewTenant();
        await postgres.ExecuteAsync("""
            create or replace function contacts_redact() returns trigger language plpgsql as $$
            begin if NEW."Name" like 'Redact %' then NEW."Name" := 'Redacted'; end if; return NEW; end $$;
            drop trigger if exists contacts_redact on contacts;
            create trigger contacts_redact before insert or update on contacts for each row execute function contacts_redact();
            """);
        try
        {
            await AppAsync(tenant, Insert(Guid.CreateVersion7(), tenant, "Redact Hollis"));

            Assert.Equal("", await FoundAsync(tenant, "hollis"));
            Assert.Equal("Redacted", await FoundAsync(tenant, "redacted"));
            Assert.Equal(0, await WordsAsync("hollis"));
        }
        finally
        {
            await postgres.ExecuteAsync("drop trigger contacts_redact on contacts;");
        }
    }

    [Fact]
    public async Task A_personal_value_changed_cleared_or_its_last_row_deleted_leaves_none_of_its_words()
    {
        await TablesAsync();
        var tenant = NewTenant();
        var (first, second) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        await AppAsync(tenant, Insert(first, tenant, "Pia Holm", note: "allergic penicillinxq"), Insert(second, tenant, "Lev Holm", note: "diabetesxq"));

        await AppAsync(tenant, $"""update contacts set "Note" = 'asthmaxq' where "Id" = '{first}'""");
        Assert.Equal(0, await WordsAsync("penicillinxq"));
        await AppAsync(tenant, $"""update contacts set "Note" = null where "Id" = '{first}'""");
        Assert.Equal(0, await WordsAsync("asthmaxq"));
        await AppAsync(tenant, $"""delete from contacts where "Id" = '{second}'""");
        Assert.Equal(0, await WordsAsync("diabetesxq"));
        Assert.Equal("Pia Holm", await FoundAsync(tenant, "holm"));
    }

    [Fact]
    public async Task A_write_rolled_back_keeps_nothing_it_wrote()
    {
        await TablesAsync();
        var tenant = NewTenant();
        await using (var connection = new NpgsqlConnection(postgres.App))
        {
            await connection.OpenAsync(Ct);
            await using var tx = await connection.BeginTransactionAsync(Ct);
            await using var scope = new NpgsqlCommand($"select set_config('levee.scope', '{tenant}', true)", connection, tx);
            await scope.ExecuteNonQueryAsync(Ct);
            await using var insert = new NpgsqlCommand(Insert(Guid.CreateVersion7(), tenant, "Rollbackxq Nilsen"), connection, tx);
            await insert.ExecuteNonQueryAsync(Ct);
            await tx.RollbackAsync(Ct);
        }

        Assert.Equal("", await FoundAsync(tenant, "rollbackxq"));
        Assert.Equal(0, await WordsAsync("rollbackxq"));
    }

    /// <summary>
    /// Two writers of one word: one removing its last use, one adding a use. In either order of commit, no posting is left without
    /// its word and no word without a posting.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_words_last_use_removed_while_another_writer_adds_one_leaves_neither_an_orphan_nor_a_stray(bool removerFirst)
    {
        await TablesAsync();
        var tenant = NewTenant();
        var word = $"race{Guid.CreateVersion7():N}"[..20];
        var gone = Guid.CreateVersion7();
        await AppAsync(tenant, Insert(gone, tenant, $"Old {word}"));

        await using var remover = await OpenAsync(tenant);
        await using var adder = await OpenAsync(tenant);
        if (removerFirst)
        {
            await RunAsync(remover, $"""delete from contacts where "Id" = '{gone}'""");
            var adding = RunAsync(adder, Insert(Guid.CreateVersion7(), tenant, $"New {word}"));
            await Task.Delay(300, Ct);
            await RunAsync(remover, "commit");
            await adding;
            await RunAsync(adder, "commit");
        }
        else
        {
            await RunAsync(adder, Insert(Guid.CreateVersion7(), tenant, $"New {word}"));
            var removing = RunAsync(remover, $"""delete from contacts where "Id" = '{gone}'""");
            await Task.Delay(300, Ct);
            await RunAsync(adder, "commit");
            await removing;
            await RunAsync(remover, "commit");
        }

        var generation = await GenerationAsync();
        Assert.Equal(1, await postgres.CountAsync($"select count(*) from levee_search_{generation}_words where term = $1", word));
        Assert.Equal(1, await postgres.CountAsync($"select count(*) from levee_search_{generation}_terms where term = $1", word));
        Assert.Equal("New " + word, await FoundAsync(tenant, word));
    }

    /// <summary>
    /// Two writers updating rows that share words at once, one rolled back and sent again: every word kept has a posting and every
    /// posting its word, and both rows are found as they end.
    /// </summary>
    [Fact]
    public async Task Overlapping_updates_one_rolled_back_and_retried_leave_every_word_and_posting_paired()
    {
        await TablesAsync();
        var tenant = NewTenant();
        var (first, second) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        await AppAsync(tenant, Insert(first, tenant, "Overlapxq Alpha"), Insert(second, tenant, "Overlapxq Beta"));

        await using var one = await OpenAsync(tenant);
        await using var two = await OpenAsync(tenant);
        await RunAsync(one, $"""update contacts set "Name" = 'Overlapxq Gamma' where "Id" = '{first}'""");
        await RunAsync(two, $"""update contacts set "Name" = 'Overlapxq Delta' where "Id" = '{second}'""");
        await RunAsync(one, "rollback");
        await RunAsync(two, "commit");
        await AppAsync(tenant, $"""update contacts set "Name" = 'Overlapxq Gamma' where "Id" = '{first}'""");

        var generation = await GenerationAsync();
        Assert.Equal(0, await postgres.CountAsync($"""
            select count(*) from levee_search_{generation}_terms p
            where not exists (select 1 from levee_search_{generation}_words w where w.scope = p.scope and w.term = p.term)
            """));
        Assert.Equal(0, await postgres.CountAsync($"""
            select count(*) from levee_search_{generation}_words w
            where not exists (select 1 from levee_search_{generation}_terms p where p.scope = w.scope and p.term = w.term)
            """));
        Assert.Equal(["Overlapxq Delta", "Overlapxq Gamma"], (await FoundAsync(tenant, "overlapxq")).Split(", ").Order(StringComparer.Ordinal));
        Assert.Equal(0, await WordsAsync("alpha"));
    }

    private async Task<NpgsqlConnection> OpenAsync(string tenant)
    {
        var connection = new NpgsqlConnection(postgres.App);
        await connection.OpenAsync(Ct);
        await RunAsync(connection, "begin");
        await RunAsync(connection, $"select set_config('levee.scope', '{tenant}', true)");
        return connection;
    }

    private static async Task RunAsync(NpgsqlConnection connection, string sql)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(Ct);
    }
}
