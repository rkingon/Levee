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

        Assert.Equal(0, await postgres.CountAsync($"select (select count(*) from levee_search_{generation}_words) + (select count(*) from levee_search_{generation}_terms) + (select count(*) from levee_search_{generation}_loose)"));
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
        await AppAsync(tenant, Insert(first, tenant, "Overlapxq Alphaovxq"), Insert(second, tenant, "Overlapxq Beta"));

        await using var one = await OpenAsync(tenant);
        await using var two = await OpenAsync(tenant);
        await RunAsync(one, $"""update contacts set "Name" = 'Overlapxq Gamma' where "Id" = '{first}'""");
        await RunAsync(two, $"""update contacts set "Name" = 'Overlapxq Delta' where "Id" = '{second}'""");
        await RunAsync(one, "rollback");
        await RunAsync(two, "commit");
        await AppAsync(tenant, $"""update contacts set "Name" = 'Overlapxq Gamma' where "Id" = '{first}'""");

        var generation = await GenerationAsync();
        Assert.Equal(0, await postgres.CountAsync($"""
            select count(*) from levee_search_{generation}_words w
            where w.scope = $1 and not exists (select 1 from levee_search_{generation}_terms p where p.scope = w.scope and p.term = w.term and p.word = w.id)
            """, tenant));
        Assert.Equal("", await DriftAsync());
        Assert.Equal(["Overlapxq Delta", "Overlapxq Gamma"], (await FoundAsync(tenant, "overlapxq")).Split(", ").Order(StringComparer.Ordinal));
        Assert.Equal(0, await WordsAsync("alphaovxq"));
    }

    /// <summary>
    /// A word other rows still use, dropped from a row in a transaction left open: another writer inserting a row with it, renaming
    /// a row that keeps it, giving it to a row that hadn't it, or dropping it from a fourth row, waits for nothing.
    /// </summary>
    [Fact]
    public async Task A_word_other_rows_use_dropped_in_an_open_transaction_makes_no_writer_of_it_wait()
    {
        await TablesAsync();
        var tenant = NewTenant();
        var ids = Enumerable.Range(0, 5).Select(_ => Guid.CreateVersion7()).ToArray();
        await AppAsync(tenant, Insert(ids[0], tenant, "Sharedxq Alpha"), Insert(ids[1], tenant, "Sharedxq Beta"), Insert(ids[2], tenant, "Sharedxq Gamma"),
            Insert(ids[3], tenant, "Sharedxq Delta"), Insert(ids[4], tenant, "Lonexq Row"));

        await using var dropping = await OpenAsync(tenant);
        await RunAsync(dropping, $"""update contacts set "Name" = 'Alpha' where "Id" = '{ids[0]}'""");
        foreach (var write in new[]
                 {
                     Insert(Guid.CreateVersion7(), tenant, "Sharedxq Epsilon"),
                     $"""update contacts set "Name" = 'Sharedxq Betty' where "Id" = '{ids[1]}'""",
                     $"""update contacts set "Name" = 'Sharedxq Lonexq' where "Id" = '{ids[4]}'""",
                     $"""update contacts set "Name" = 'Gamma' where "Id" = '{ids[2]}'""",
                 })
        {
            await using var other = await OpenAsync(tenant);
            await RunAsync(other, write);
            await RunAsync(other, "rollback");
        }
        await RunAsync(dropping, "commit");

        Assert.Equal("", await DriftAsync());
    }

    /// <summary>Two writers each dropping two words other rows still use, from rows of their own, in crossed orders: no deadlock, no wait.</summary>
    [Fact]
    public async Task Writers_dropping_shared_words_in_crossed_orders_never_wait_or_deadlock()
    {
        await TablesAsync();
        var tenant = NewTenant();
        var ids = Enumerable.Range(0, 6).Select(_ => Guid.CreateVersion7()).ToArray();
        await AppAsync(tenant, Insert(ids[0], tenant, "Crossaxq One"), Insert(ids[1], tenant, "Crossbxq Two"), Insert(ids[2], tenant, "Crossbxq Three"),
            Insert(ids[3], tenant, "Crossaxq Four"), Insert(ids[4], tenant, "Crossaxq Crossbxq"), Insert(ids[5], tenant, "Crossaxq Crossbxq"));

        await using var a = await OpenAsync(tenant);
        await using var b = await OpenAsync(tenant);
        await RunAsync(a, $"""update contacts set "Name" = 'One' where "Id" = '{ids[0]}'""");
        await RunAsync(b, $"""update contacts set "Name" = 'Three' where "Id" = '{ids[2]}'""");
        await RunAsync(a, $"""update contacts set "Name" = 'Two' where "Id" = '{ids[1]}'""");
        await RunAsync(b, $"""update contacts set "Name" = 'Four' where "Id" = '{ids[3]}'""");
        await RunAsync(a, "commit");
        await RunAsync(b, "commit");

        Assert.Equal("", await DriftAsync());
    }

    /// <summary>Two writers giving a scope the same new words, each with its transaction open, in crossed orders: neither waits.</summary>
    [Fact]
    public async Task Writers_giving_a_scope_the_same_new_words_never_wait_on_each_other()
    {
        await TablesAsync();
        var tenant = NewTenant();
        await using var a = await OpenAsync(tenant);
        await using var b = await OpenAsync(tenant);
        await RunAsync(a, Insert(Guid.CreateVersion7(), tenant, "Kumquatxq Person"));
        await RunAsync(b, Insert(Guid.CreateVersion7(), tenant, "Zeppelinxq Person"));
        await RunAsync(a, Insert(Guid.CreateVersion7(), tenant, "Zeppelinxq Other"));
        await RunAsync(b, Insert(Guid.CreateVersion7(), tenant, "Kumquatxq Other"));
        await RunAsync(a, "commit");
        await RunAsync(b, "commit");

        Assert.Equal("Kumquatxq Other, Kumquatxq Person", string.Join(", ", (await FoundAsync(tenant, "kumquatxq")).Split(", ").Order(StringComparer.Ordinal)));
        Assert.Equal("", await DriftAsync());
    }

    /// <summary>
    /// The last two rows using a word, each dropped by its own writer, both snapshots taken first: both commit (contention retried),
    /// and neither the word nor a posting of it is left.
    /// </summary>
    [Theory]
    [InlineData(System.Data.IsolationLevel.ReadCommitted)]
    [InlineData(System.Data.IsolationLevel.RepeatableRead)]
    [InlineData(System.Data.IsolationLevel.Serializable)]
    public async Task The_last_two_uses_of_a_word_dropped_at_once_leave_neither_the_word_nor_a_posting(System.Data.IsolationLevel isolation)
    {
        await TablesAsync();
        var tenant = NewTenant();
        var word = $"lastxq{Guid.CreateVersion7():N}"[..20];
        var (one, two) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        await AppAsync(tenant, Insert(one, tenant, $"{word} One"), Insert(two, tenant, $"{word} Two"));

        await RaceAsync(tenant, isolation, $"""delete from contacts where "Id" = '{one}'""", $"""update contacts set "Name" = 'Two' where "Id" = '{two}'""");
        Assert.Equal("", await DriftAsync());
        await postgres.ExecuteAsync(LeveeSchema.FillSearch());

        Assert.Equal(0, await WordsAsync(word));
        Assert.Equal("", await DriftAsync());
    }

    /// <summary>
    /// The last use of a word dropped while another writer adds a row with it, in either order: the added row is found by the word and
    /// by a typo of it, and the word has a copy and a posting.
    /// </summary>
    [Theory]
    [InlineData(System.Data.IsolationLevel.ReadCommitted, true)]
    [InlineData(System.Data.IsolationLevel.ReadCommitted, false)]
    [InlineData(System.Data.IsolationLevel.RepeatableRead, true)]
    [InlineData(System.Data.IsolationLevel.RepeatableRead, false)]
    [InlineData(System.Data.IsolationLevel.Serializable, true)]
    [InlineData(System.Data.IsolationLevel.Serializable, false)]
    public async Task A_words_last_use_dropped_while_another_writer_adds_it_leaves_the_added_row_found(System.Data.IsolationLevel isolation, bool dropFirst)
    {
        await TablesAsync();
        var tenant = NewTenant();
        var (gone, added) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        await AppAsync(tenant, Insert(gone, tenant, "Mirrorxqz Gone"));
        var drop = $"""update contacts set "Name" = 'Gone' where "Id" = '{gone}'""";
        var add = Insert(added, tenant, "Mirrorxqz Added");

        await RaceAsync(tenant, isolation, dropFirst ? drop : add, dropFirst ? add : drop);

        Assert.Equal("Mirrorxqz Added", await FoundAsync(tenant, "mirrorxqz"));
        Assert.Equal("Mirrorxqz Added", await FoundAsync(tenant, "mirroxrqz"));
        Assert.Equal("", await DriftAsync());
    }

    /// <summary>
    /// Under repeatable read or serializable, a rename, a field cleared and a delete, dropping words other rows still use and one
    /// word's last use: each taken as the table unsearched takes it.
    /// </summary>
    [Theory]
    [InlineData(System.Data.IsolationLevel.RepeatableRead)]
    [InlineData(System.Data.IsolationLevel.Serializable)]
    public async Task A_repeatable_read_or_serializable_write_dropping_words_commits(System.Data.IsolationLevel isolation)
    {
        await TablesAsync();
        var tenant = NewTenant();
        var ids = Enumerable.Range(0, 4).Select(_ => Guid.CreateVersion7()).ToArray();
        await AppAsync(tenant, Insert(ids[0], tenant, "Keptxq Alpha", note: "notexq"), Insert(ids[1], tenant, "Keptxq Beta", note: "notexq"),
            Insert(ids[2], tenant, "Keptxq Onlyxq"), Insert(ids[3], tenant, "Keptxq Delta"));

        await using var connection = await OpenAsync(tenant, isolation);
        await RunAsync(connection, $"""update contacts set "Name" = 'Alpha' where "Id" = '{ids[0]}'""");
        await RunAsync(connection, $"""update contacts set "Note" = null where "Id" = '{ids[1]}'""");
        await RunAsync(connection, $"""delete from contacts where "Id" = '{ids[2]}'""");
        await RunAsync(connection, "commit");
        Assert.Equal("", await DriftAsync());
        await postgres.ExecuteAsync(LeveeSchema.FillSearch());

        Assert.Equal(0, await WordsAsync("onlyxq"));
        Assert.Equal("Keptxq Beta, Keptxq Delta", string.Join(", ", (await FoundAsync(tenant, "keptxq")).Split(", ").Order(StringComparer.Ordinal)));
        Assert.Equal("", await DriftAsync());
    }

    /// <summary>
    /// A repeatable-read writer whose snapshot still shows a row another deleted since, inserting a row with the same key and words:
    /// refused as contention to retry, never committed with the postings it took for still there.
    /// </summary>
    [Theory]
    [InlineData(System.Data.IsolationLevel.RepeatableRead)]
    [InlineData(System.Data.IsolationLevel.Serializable)]
    public async Task A_key_used_again_on_a_snapshot_older_than_its_rows_delete_is_kept_or_retried(System.Data.IsolationLevel isolation)
    {
        await TablesAsync();
        var tenant = NewTenant();
        var id = Guid.CreateVersion7();
        await AppAsync(tenant, Insert(id, tenant, "Reusedxq Person"));

        await RaceAsync(tenant, isolation, $"""delete from contacts where "Id" = '{id}'""", Insert(id, tenant, "Reusedxq Person"));

        Assert.Equal("Reusedxq Person", await FoundAsync(tenant, "reusedxq"));
        Assert.Equal("", await DriftAsync());
    }

    /// <summary>
    /// Two copies of a word, each with an untouched use, made by two writers giving the scope the word at once. A writer adds the
    /// word to a row, its transaction open; another drops the use of the copy the first doesn't name: it waits for nothing, at every
    /// isolation.
    /// </summary>
    [Theory]
    [InlineData(System.Data.IsolationLevel.ReadCommitted)]
    [InlineData(System.Data.IsolationLevel.RepeatableRead)]
    [InlineData(System.Data.IsolationLevel.Serializable)]
    public async Task Dropping_one_copys_last_use_waits_for_no_writer_while_the_word_has_untouched_uses(System.Data.IsolationLevel isolation)
    {
        await TablesAsync();
        var tenant = NewTenant();
        var word = $"copyxq{Guid.CreateVersion7():N}"[..18];
        var (_, other) = await TwoCopiesAsync(tenant, word);

        await InterleavedAsync(tenant, isolation,
            [Insert(Guid.CreateVersion7(), tenant, $"{word} Added")],
            [$"""delete from contacts where "Id" = '{other}'"""]);

        Assert.Equal("", await DriftAsync());
    }

    /// <summary>
    /// Two words each with two copies, every copy with an untouched use. One writer adds the first word and drops the use of the
    /// second's copy the other writer's addition doesn't name; the other the reverse, crossed: neither waits, neither deadlocks.
    /// </summary>
    [Theory]
    [InlineData(System.Data.IsolationLevel.ReadCommitted)]
    [InlineData(System.Data.IsolationLevel.RepeatableRead)]
    [InlineData(System.Data.IsolationLevel.Serializable)]
    public async Task Writers_crossing_two_words_copies_never_wait_or_deadlock_while_each_word_has_untouched_uses(System.Data.IsolationLevel isolation)
    {
        await TablesAsync();
        var tenant = NewTenant();
        var (alpha, beta) = ($"crossaxq{Guid.CreateVersion7():N}"[..18], $"crossbxq{Guid.CreateVersion7():N}"[..18]);
        var (_, alphaOther) = await TwoCopiesAsync(tenant, alpha);
        var (_, betaOther) = await TwoCopiesAsync(tenant, beta);

        await InterleavedAsync(tenant, isolation,
            [Insert(Guid.CreateVersion7(), tenant, $"{alpha} Added"), $"""delete from contacts where "Id" = '{betaOther}'"""],
            [Insert(Guid.CreateVersion7(), tenant, $"{beta} Added"), $"""delete from contacts where "Id" = '{alphaOther}'"""]);

        Assert.Equal("", await DriftAsync());
    }

    /// <summary>
    /// Two writers giving a scope a new word at once, two copies of it; a repeatable-read or serializable writer whose snapshot
    /// sees only the first; the second copy's row deleted; then that writer drops the first copy's row: neither copy is left.
    /// </summary>
    [Theory]
    [InlineData(System.Data.IsolationLevel.RepeatableRead)]
    [InlineData(System.Data.IsolationLevel.Serializable)]
    public async Task A_copy_made_after_a_snapshot_and_emptied_is_not_left_behind_by_that_snapshots_writer(System.Data.IsolationLevel isolation)
    {
        await TablesAsync();
        var tenant = NewTenant();
        var word = $"latexq{Guid.CreateVersion7():N}"[..18];
        var (first, second) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        await using var one = await OpenAsync(tenant);
        await using var two = await OpenAsync(tenant);
        await RunAsync(one, Insert(first, tenant, word));
        await RunAsync(two, Insert(second, tenant, word));
        await RunAsync(one, "commit");
        await using var late = await OpenAsync(tenant, isolation);
        await RunAsync(late, "select count(*) from contacts");
        await RunAsync(two, "commit");
        Assert.Equal(2, await postgres.CountAsync($"select count(*) from levee_search_{await GenerationAsync()}_words where term = $1", word));

        await AppAsync(tenant, $"""delete from contacts where "Id" = '{second}'""");
        await RunAsync(late, $"""delete from contacts where "Id" = '{first}'""");
        await RunAsync(late, "commit");
        Assert.Equal("", await DriftAsync());
        await postgres.ExecuteAsync(LeveeSchema.FillSearch());

        Assert.Equal(0, await WordsAsync(word));
        Assert.Equal("", await DriftAsync());
    }

    /// <summary>
    /// A writer adding a word holds the copy its posting names until it commits; a writer emptying that copy meanwhile can't
    /// lock it, so doesn't wait and doesn't drop it, but records it loose. Both commit: the posting names a live copy, and the
    /// entry leaves the list once a write sees the copy in use.
    /// </summary>
    [Fact]
    public async Task A_copy_an_adder_holds_is_recorded_loose_not_dropped_by_a_writer_emptying_it()
    {
        await TablesAsync();
        var tenant = NewTenant();
        var word = $"heldxq{Guid.CreateVersion7():N}"[..18];
        var old = Guid.CreateVersion7();
        await AppAsync(tenant, Insert(old, tenant, word));

        await using var adding = await OpenAsync(tenant);
        await RunAsync(adding, Insert(Guid.CreateVersion7(), tenant, $"{word} Added"));
        await AppAsync(tenant, $"""delete from contacts where "Id" = '{old}'""");
        Assert.Equal(1, await LooseAsync(word));
        await RunAsync(adding, "commit");

        Assert.Equal("", await DriftAsync());
        await postgres.ExecuteAsync(LeveeSchema.FillSearch());
        Assert.Equal(0, await LooseAsync(word));
        Assert.Equal($"{word} Added", await FoundAsync(tenant, word));
    }

    /// <summary>
    /// A writer that emptied a copy and dropped it, still open, holds it: a writer adding the word passes it over without
    /// waiting and names a copy of its own. Both commit: no posting names the dropped copy.
    /// </summary>
    [Fact]
    public async Task A_copy_being_dropped_is_passed_over_by_an_adder_which_makes_its_own()
    {
        await TablesAsync();
        var tenant = NewTenant();
        var word = $"dropxq{Guid.CreateVersion7():N}"[..18];
        var old = Guid.CreateVersion7();
        await AppAsync(tenant, Insert(old, tenant, word));

        await using var dropping = await OpenAsync(tenant);
        await RunAsync(dropping, $"""delete from contacts where "Id" = '{old}'""");
        await AppAsync(tenant, Insert(Guid.CreateVersion7(), tenant, $"{word} Added"));
        await RunAsync(dropping, "commit");

        Assert.Equal(0, await LooseAsync(word));
        Assert.Equal("", await DriftAsync());
        Assert.Equal($"{word} Added", await FoundAsync(tenant, word));
    }

    /// <summary>
    /// A repeatable-read or serializable writer whose snapshot still shows a copy another dropped since: adding the word to a row
    /// is refused as contention (40001), never a posting naming a copy that's gone; sent again, it names a live one.
    /// </summary>
    [Theory]
    [InlineData(System.Data.IsolationLevel.RepeatableRead)]
    [InlineData(System.Data.IsolationLevel.Serializable)]
    public async Task An_adder_whose_snapshot_shows_a_copy_dropped_since_is_refused_as_contention(System.Data.IsolationLevel isolation)
    {
        await TablesAsync();
        var tenant = NewTenant();
        var word = $"stalexq{Guid.CreateVersion7():N}"[..18];
        var old = Guid.CreateVersion7();
        await AppAsync(tenant, Insert(old, tenant, word));

        await using (var stale = await OpenAsync(tenant, isolation))
        {
            await RunAsync(stale, "select count(*) from contacts");
            await AppAsync(tenant, $"""delete from contacts where "Id" = '{old}'""");
            var refused = await Assert.ThrowsAsync<PostgresException>(() => RunAsync(stale, Insert(Guid.CreateVersion7(), tenant, $"{word} Late")));
            Assert.Equal(PostgresErrorCodes.SerializationFailure, refused.SqlState);
            await RunAsync(stale, "rollback");
        }
        await using (var again = await OpenAsync(tenant, isolation))
        {
            await RunAsync(again, Insert(Guid.CreateVersion7(), tenant, $"{word} Late"));
            await RunAsync(again, "commit");
        }

        Assert.Equal("", await DriftAsync());
        Assert.Equal($"{word} Late", await FoundAsync(tenant, word));
    }

    /// <summary>
    /// An adder's savepoint rolled back lets go of the copy with its posting, so a writer emptying it drops it at once; one
    /// released keeps holding it, so it's recorded loose instead. Either way no posting names a copy that's gone.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_adders_savepoint_rolled_back_or_released_decides_whether_an_emptied_copy_is_dropped_or_recorded(bool rolledBack)
    {
        await TablesAsync();
        var tenant = NewTenant();
        var word = $"savexq{Guid.CreateVersion7():N}"[..18];
        var old = Guid.CreateVersion7();
        await AppAsync(tenant, Insert(old, tenant, word));

        await using var adding = await OpenAsync(tenant);
        await RunAsync(adding, $"savepoint s; {Insert(Guid.CreateVersion7(), tenant, $"{word} Added")}; {(rolledBack ? "rollback to" : "release")} savepoint s");
        await AppAsync(tenant, $"""delete from contacts where "Id" = '{old}'""");
        await RunAsync(adding, "commit");

        Assert.Equal(rolledBack ? 0 : 1, await LooseAsync(word));
        Assert.Equal(rolledBack ? 0 : 2, await WordsAsync(word));
        Assert.Equal("", await DriftAsync());
    }

    /// <summary>
    /// A loose copy a writer is adding to: cleanup by another write can't lock it, so leaves the entry, never waiting; once the
    /// adder commits, the next cleanup finds the copy in use and takes it off the list.
    /// </summary>
    [Fact]
    public async Task Cleanup_racing_an_adder_leaves_the_entry_until_the_copy_can_be_judged()
    {
        await TablesAsync();
        var tenant = NewTenant();
        var word = $"tidyxq{Guid.CreateVersion7():N}"[..18];
        var old = Guid.CreateVersion7();
        await AppAsync(tenant, Insert(old, tenant, word));
        await using (var held = await OpenAsync(tenant))
        {
            await RunAsync(held, Insert(Guid.CreateVersion7(), tenant, $"{word} Held"));
            await AppAsync(tenant, $"""delete from contacts where "Id" = '{old}'""");
            await RunAsync(held, "rollback");
        }
        Assert.Equal(1, await LooseAsync(word));

        await using var adding = await OpenAsync(tenant);
        await RunAsync(adding, Insert(Guid.CreateVersion7(), tenant, $"{word} Added"));
        await postgres.ExecuteAsync(LeveeSchema.FillSearch());
        Assert.Equal(1, await LooseAsync(word));
        await RunAsync(adding, "commit");
        await postgres.ExecuteAsync(LeveeSchema.FillSearch());

        Assert.Equal(0, await LooseAsync(word));
        Assert.Equal("", await DriftAsync());
    }

    /// <summary>
    /// Cleanup takes an entry off the list only if it read it: of two entries for a copy in use, cleanup reading one leaves the
    /// other, so an entry recorded after cleanup looked always survives it.
    /// </summary>
    [Fact]
    public async Task Cleanup_takes_off_the_list_only_the_entries_it_read()
    {
        await TablesAsync();
        var tenant = NewTenant();
        var word = $"readxq{Guid.CreateVersion7():N}"[..18];
        await AppAsync(tenant, Insert(Guid.CreateVersion7(), tenant, word));
        var generation = await GenerationAsync();
        await postgres.ExecuteAsync($"""
            delete from levee_search_{generation}_loose;
            insert into levee_search_{generation}_loose (scope, term, id) select scope, term, id from levee_search_{generation}_words where term = '{word}';
            insert into levee_search_{generation}_loose (scope, term, id) select scope, term, id from levee_search_{generation}_words where term = '{word}';
            """);

        Assert.Equal(1, await postgres.CountAsync($"select levee_search_{generation}_tidy(1, null)::bigint"));

        Assert.Equal(1, await LooseAsync(word));
    }

    /// <summary>
    /// A posting whose deletion a savepoint rolled back keeps a nonzero xmax for good, as does one an old lock was taken on: a
    /// write may record its copy loose, but cleanup judges it in use, so an uncontended transaction leaves nothing listed.
    /// </summary>
    [Fact]
    public async Task A_copy_whose_posting_a_rolled_back_delete_marked_is_judged_in_use_and_leaves_the_list()
    {
        await TablesAsync();
        var tenant = NewTenant();
        var (kept, gone) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        await AppAsync(tenant, Insert(gone, tenant, "Gonezq Markxq"));
        await AppAsync(tenant,
            Insert(kept, tenant, "Savepointzq Markxq"),
            $"""savepoint s; update contacts set "Name" = 'Other', "Note" = 'other' where "Id" = '{kept}'; rollback to savepoint s""",
            $"""savepoint t; delete from contacts where "Id" = '{gone}'; release savepoint t""");

        Assert.Equal(0, await LooseAsync("markxq"));
        Assert.Equal("", await DriftAsync());
        Assert.Equal("Savepointzq Markxq", await FoundAsync(tenant, "markxq"));
    }

    /// <summary>
    /// A thousand entries cleanup can't judge yet (their copies held by a writer still open) ahead of one it can: the Tool's
    /// fill goes through the whole list once and drops it, and a write's few judge least-lately-tried entries first, so one
    /// recorded after them is judged by the next write.
    /// </summary>
    [Fact]
    public async Task Entries_that_cant_be_cleared_yet_never_hide_one_that_can()
    {
        await TablesAsync();
        var tenant = NewTenant();
        var ids = Enumerable.Range(0, 1000).Select(_ => Guid.CreateVersion7()).ToArray();
        await AppAsync(tenant, [.. ids.Chunk(250).Select(chunk => string.Join(";", chunk.Select((id, i) => Insert(id, tenant, $"stuckxq{Guid.NewGuid():N}"[..20]))))]);
        var generation = await GenerationAsync();
        await using var holding = await OpenAsync(tenant);
        await RunAsync(holding, $"""delete from contacts where "Tenant" = '{tenant}' and "Name" like 'stuckxq%'""");
        await postgres.ExecuteAsync($"""
            delete from levee_search_{generation}_loose;
            insert into levee_search_{generation}_loose (scope, term, id) select scope, term, id from levee_search_{generation}_words where scope = '{tenant}' and term like 'stuckxq%';
            with copy as (insert into levee_search_{generation}_words (scope, term) values ('{tenant}', 'emptyxqa') returning scope, term, id)
            insert into levee_search_{generation}_loose (scope, term, id) select scope, term, id from copy;
            """);

        await postgres.ExecuteAsync(LeveeSchema.FillSearch());
        Assert.Equal(0, await WordsAsync("emptyxqa"));
        Assert.Equal(1000, await postgres.CountAsync($"select count(*) from levee_search_{generation}_loose"));

        await postgres.ExecuteAsync($"""
            with copy as (insert into levee_search_{generation}_words (scope, term) values ('{tenant}', 'emptyxqb') returning scope, term, id)
            insert into levee_search_{generation}_loose (scope, term, id) select scope, term, id from copy;
            """);
        await AppAsync(tenant, Insert(Guid.CreateVersion7(), tenant, "Unrelatedxq Write"));
        Assert.Equal(0, await WordsAsync("emptyxqb"));

        await RunAsync(holding, "commit");
        await postgres.ExecuteAsync(LeveeSchema.FillSearch());
        Assert.Equal(0, await postgres.CountAsync($"select count(*) from levee_search_{generation}_loose"));
        Assert.Equal("", await DriftAsync());
    }

    /// <summary>
    /// A truncate of a searched table while cleanup of its loose copies runs: the truncate waits for the cleanup, which never
    /// waits for it, and both finish.
    /// </summary>
    [Fact]
    public async Task A_truncate_during_cleanup_waits_for_it_and_both_finish()
    {
        await TablesAsync();
        var generation = await postgres.TextAsync("select id from levee_search_index where relation = 'contact_cards'::regclass");
        await postgres.ExecuteAsync($"""
            with copy as (insert into levee_search_{generation}_words (scope, term) values ('t', 'truncxq') returning scope, term, id)
            insert into levee_search_{generation}_loose (scope, term, id) select scope, term, id from copy;
            """);
        await using var cleaning = new NpgsqlConnection(postgres.Owner);
        await cleaning.OpenAsync(Ct);
        await RunAsync(cleaning, $"begin; set local lock_timeout = '10s'; select levee_search_{generation}_tidy(10, null)");

        var truncating = postgres.ExecuteAsync("set lock_timeout = '10s'; truncate contact_cards");
        await Task.WhenAny(truncating, Task.Delay(500, Ct));
        Assert.False(truncating.IsCompleted);
        await RunAsync(cleaning, "commit");
        await truncating;

        Assert.Equal(0, await postgres.CountAsync($"select count(*) from levee_search_{generation}_loose"));
    }

    /// <summary>
    /// A repeatable-read or serializable writer whose snapshot predates another's delete of a row, committed since, writing a row
    /// of the same key again: refused as contention (40001), its snapshot's postings of the key never taken as still there.
    /// </summary>
    [Theory]
    [InlineData(System.Data.IsolationLevel.RepeatableRead)]
    [InlineData(System.Data.IsolationLevel.Serializable)]
    public async Task A_key_deleted_since_the_snapshot_and_written_again_is_refused_as_contention(System.Data.IsolationLevel isolation)
    {
        await TablesAsync();
        var tenant = NewTenant();
        var id = Guid.CreateVersion7();
        await AppAsync(tenant, Insert(id, tenant, "Reusexq Person"));

        await using var late = await OpenAsync(tenant, isolation);
        await RunAsync(late, "select count(*) from contacts");
        await AppAsync(tenant, $"""delete from contacts where "Id" = '{id}'""");
        var refused = await Assert.ThrowsAsync<PostgresException>(() => RunAsync(late, Insert(id, tenant, "Reusexq Person")));

        Assert.Equal(PostgresErrorCodes.SerializationFailure, refused.SqlState);
    }

    /// <summary>
    /// A posting is live, and nobody is deleting it, if no delete touched it or its delete was rolled back, by a savepoint or a
    /// whole transaction; one a writer still open is deleting is not.
    /// </summary>
    [Fact]
    public async Task A_posting_whose_delete_rolled_back_is_live_and_one_being_deleted_is_not()
    {
        await TablesAsync();
        var tenant = NewTenant();
        var (bySavepoint, byTransaction, open, untouched) = (Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7());
        await AppAsync(tenant, Insert(bySavepoint, tenant, "Fatexq One"), Insert(byTransaction, tenant, "Fatexq Two"), Insert(open, tenant, "Fatexq Three"),
            Insert(untouched, tenant, "Fatexq Four"));
        await AppAsync(tenant, $"""savepoint s; delete from contacts where "Id" = '{bySavepoint}'; rollback to savepoint s""");
        await using (var rolledBack = await OpenAsync(tenant))
        {
            await RunAsync(rolledBack, $"""delete from contacts where "Id" = '{byTransaction}'""");
            await RunAsync(rolledBack, "rollback");
        }
        await using var deleting = await OpenAsync(tenant);
        await RunAsync(deleting, $"""delete from contacts where "Id" = '{open}'""");
        var generation = await GenerationAsync();
        async Task<string> LiveAsync(Guid key) => await postgres.TextAsync(
            $"select string_agg(levee_search_live(p.xmax)::text, ',') from levee_search_{generation}_terms p where p.key = $1 and p.term = 'fatexq'", key);

        Assert.Equal("true", await LiveAsync(bySavepoint));
        Assert.Equal("true", await LiveAsync(byTransaction));
        Assert.Equal("false", await LiveAsync(open));
        Assert.Equal("true", await LiveAsync(untouched));
        await RunAsync(deleting, "rollback");
    }

    /// <summary>
    /// A row's 32-bit xmax read as the full transaction id nearest the snapshot's next, either side of an epoch's end: an id
    /// just before the wrap is the old epoch's, one just after is the new one's, whichever side the next id is on.
    /// </summary>
    [Theory]
    [InlineData(4294967290L, 4294967306L, 4294967290L)]
    [InlineData(10L, 4294967306L, 4294967306L)]
    [InlineData(10L, 4294967290L, 4294967306L)]
    [InlineData(4294967290L, 4294967280L, 4294967290L)]
    [InlineData(4294967290L, 8589934600L, 8589934586L)]
    [InlineData(2L, 1000L, -1L)]
    public async Task An_xmax_is_read_in_the_epoch_nearest_the_snapshots_next_id(long xmax, long next, long expected)
    {
        await TablesAsync();
        var full = await postgres.TextAsync($"select coalesce(levee_search_xid8('{xmax}'::xid, {next})::text, '-1')");

        Assert.Equal(expected.ToString(System.Globalization.CultureInfo.InvariantCulture), full);
    }

    /// <summary>How many loose entries of the table's generation are copies of <paramref name="term"/>.</summary>
    private async Task<long> LooseAsync(string term) =>
        await postgres.CountAsync($"select count(*) from levee_search_{await GenerationAsync()}_loose where term = $1", term);

    /// <summary>
    /// Writers racing, each transaction at read committed, repeatable read or serializable, some writes inside savepoints rolled
    /// back or released, some transactions rolled back, contention retried. Three shapes: broad (a few words that come and go,
    /// so a word often has several copies, every row of a word rewritten at once; in one a fill runs beside them), single (one
    /// row a write over a couple of hundred words), and real (thousands of rows and words, skewed, mostly single rows, one write
    /// in ten rewriting twenty to a hundred). After it every posting names a live copy, every copy has a posting, what's kept is
    /// a fresh fill; and no read-committed writer was seen waiting on a copy but one being emptied.
    /// </summary>
    [Theory]
    [InlineData(1000, 6, 5, false, true, "broad")]
    [InlineData(2000, 10, 3, false, true, "broad")]
    [InlineData(3000, 6, 4, true, true, "broad")]
    [InlineData(4000, 6, 200, false, true, "single")]
    [InlineData(5000, 8, 3000, false, true, "real")]
    [InlineData(1000, 6, 5, false, false, "broad")]
    [InlineData(2000, 10, 3, false, false, "broad")]
    [InlineData(4000, 6, 200, false, false, "single")]
    [InlineData(5000, 8, 3000, false, false, "real")]
    public async Task Writers_at_every_isolation_with_savepoints_and_rollbacks_leave_exactly_what_a_fresh_fill_holds(int seed, int writers, int words, bool filling, bool searched, string shape)
    {
        // searched false: the same writes on the table unsearched, the control its contention is measured against.
        var broad = shape == "broad";
        var real = shape == "real";
        // A run of its own adds an offset to every seed, so the same shapes are raced on other interleavings.
        seed += int.TryParse(Environment.GetEnvironmentVariable("LEVEE_SEARCH_RACE_SEED"), out var offset) ? offset : 0;
        var transactions = int.TryParse(Environment.GetEnvironmentVariable("LEVEE_SEARCH_RACE_TRANSACTIONS"), out var count) ? count : 300;
        string table;
        if (filling)
        {
            table = seed % 2 == 0 ? FillRaceRows.Table : FillRaceOddRows.Table;
            await FillingAsync(table, seed % 2 == 0 ? Model<FillRaceRows>() : Model<FillRaceOddRows>());
        }
        else if (searched)
        {
            await TablesAsync();
            table = "contacts";
        }
        else
        {
            table = "race_plain";
            await postgres.ExecuteAsync($"""
                create table if not exists {table} ("Id" uuid primary key, "Tenant" text not null, "Name" text not null, "Active" boolean not null default true, "Note" text);
                {LeveeSchema.Isolation(table, "Tenant")}
                """);
        }
        var scopes = filling ? ["t1", "t2"] : Enumerable.Range(0, real ? 4 : 2).Select(_ => NewTenant()).ToArray();
        // Letters only, so typos are forgiven as in a name: race, then the index in base 26.
        string WordOf(int i) => "race" + string.Concat(Enumerable.Range(0, 3).Select(d => (char)('a' + (i / (int)Math.Pow(26, d)) % 26))) + "xq";
        var vocabulary = Enumerable.Range(0, words).Select(WordOf).ToArray();
        // In the real shape a few words are in many rows and a long tail in one or two.
        string Pick(Random r) => vocabulary[real ? (int)(vocabulary.Length * Math.Pow(r.NextDouble(), 3)) : r.Next(vocabulary.Length)];
        string Phrase(Random r) => string.Join(" ", Enumerable.Range(0, 1 + r.Next(2)).Select(_ => Pick(r)));
        var ids = Enumerable.Range(0, real ? 5000 : 30).Select(_ => Guid.CreateVersion7()).ToArray();
        string Row(Guid id, string scope, string name) => searched && !filling
            ? Insert(id, scope, name)
            : $"""insert into {table} ("Id", "Tenant", "Name") values ('{id}', '{scope}', '{name}')""";
        foreach (var chunk in ids.Select((id, i) => (id, i)).Chunk(500))
        {
            await postgres.ExecuteAsync("select set_config('levee.platform', 'on', false);" + string.Join(";", chunk.Select(c => Row(c.id, scopes[c.i % scopes.Length], Phrase(new Random(seed + c.i))))));
        }
        string Some(Random r) => $"'{ids[r.Next(ids.Length)]}'";
        string Write(Random r) => (broad ? r.Next(filling ? 6 : 7) : real && r.Next(10) == 0 ? 7 : new[] { 0, 1, 2, 3, 5, 6 }[r.Next(filling ? 5 : 6)]) switch
        {
            0 => $"""update {table} set "Name" = '{Phrase(r)}' where "Id" = {Some(r)}""",
            1 => $"""delete from {table} where "Id" = {Some(r)}""",
            2 => Row(Guid.CreateVersion7(), scopes[r.Next(scopes.Length)], Phrase(r)),
            3 => $"""update {table} set "Tenant" = '{scopes[r.Next(scopes.Length)]}' where "Id" = {Some(r)}""",
            4 => $"""update {table} set "Name" = '{Phrase(r)}' where "Tenant" = '{scopes[r.Next(scopes.Length)]}' and "Name" like '%{Pick(r)}%'""",
            5 => $"""update {table} set "Id" = gen_random_uuid() where "Id" = {Some(r)}""",
            6 => $"""update {table} set "Note" = {(r.Next(2) == 0 ? "null" : $"'{Phrase(r)}'")} where "Id" = {Some(r)}""",
            _ => $"""update {table} set "Name" = '{Phrase(r)}' where "Id" = any (array[{string.Join(", ", Enumerable.Range(0, r.Next(20, 101)).Select(_ => Some(r)))}]::uuid[])""",
        };
        var levels = Environment.GetEnvironmentVariable("LEVEE_SEARCH_RACE_LEVELS") is { Length: > 0 } only ? only.Split(',') : new[] { "read committed", "repeatable read", "serializable" };
        var generation = searched ? await postgres.TextAsync($"select max(id) from levee_search_index where relation = '{table}'::regclass") : "";
        var contention = new System.Collections.Concurrent.ConcurrentDictionary<string, int>(StringComparer.Ordinal);
        var durations = new System.Collections.Concurrent.ConcurrentBag<(string Level, bool Bulk, double Ms)>();
        var transactionsAt = new System.Collections.Concurrent.ConcurrentDictionary<string, int>(StringComparer.Ordinal);
        var recent = new System.Collections.Concurrent.ConcurrentDictionary<int, Queue<string>>();
        var levelOf = new System.Collections.Concurrent.ConcurrentDictionary<int, string>();
        var waits = new System.Collections.Concurrent.ConcurrentBag<string>();
        var retried = 0;
        var allowed = 0;
        var leveeWaits = new System.Collections.Concurrent.ConcurrentBag<string>();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Ct);

        void Note(int writer, string line)
        {
            var log = recent.GetOrAdd(writer, _ => new Queue<string>());
            lock (log)
            {
                log.Enqueue(line);
                while (log.Count > 12)
                {
                    log.Dequeue();
                }
            }
        }

        async Task WriterAsync(int writer)
        {
            var random = new Random(seed * 100 + writer);
            await using var connection = new NpgsqlConnection(postgres.App);
            await connection.OpenAsync(Ct);
            var pid = connection.ProcessID;
            for (var t = 0; t < transactions; t++)
            {
                var level = levels[random.Next(levels.Length)];
                var writes = Enumerable.Range(0, broad ? 1 + random.Next(3) : 1).Select(_ => (Sql: Write(random), Savepoint: random.Next(5))).ToList();
                var commit = random.Next(6) != 0;
                for (var attempt = 0; ; attempt++)
                {
                    levelOf[pid] = level;
                    try
                    {
                        await RunAsync(connection, $"begin isolation level {level}; select set_config('levee.platform', 'on', true); set local lock_timeout = '20s'; set local statement_timeout = '25s'");
                        foreach (var (sql, savepoint) in writes)
                        {
                            var started = TimeProvider.System.GetTimestamp();
                            try
                            {
                                await RunAsync(connection, savepoint switch
                                {
                                    0 => $"savepoint s; {sql}; rollback to savepoint s",
                                    1 => $"savepoint s; {sql}; release savepoint s",
                                    _ => sql,
                                });
                            }
                            finally
                            {
                                durations.Add((level, sql.Contains("any (array[", StringComparison.Ordinal), TimeProvider.System.GetElapsedTime(started).TotalMilliseconds));
                            }
                        }
                        await RunAsync(connection, commit ? "commit" : "rollback");
                        transactionsAt.AddOrUpdate(level, 1, (_, n) => n + 1);
                        Note(writer, $"{level}: {string.Join(" | ", writes.Select(w => $"[{w.Savepoint}] {w.Sql}"))} -> {(commit ? "committed" : "rolled back")}");
                        break;
                    }
                    // In the broad shapes, waits that add up (a lock waited past its bound, a statement past its own) are contention
                    // too: concurrent rewrites of the same words across the same rows, retried. Elsewhere they fail the test.
                    catch (PostgresException e) when ((e.SqlState is PostgresErrorCodes.SerializationFailure or PostgresErrorCodes.DeadlockDetected
                                                       || (broad && e.SqlState is PostgresErrorCodes.LockNotAvailable or PostgresErrorCodes.QueryCanceled)) && attempt < 100)
                    {
                        Interlocked.Increment(ref retried);
                        contention.AddOrUpdate($"{level}|{e.SqlState} {(Where(e).StartsWith("in Levee", StringComparison.Ordinal) ? "Levee's tables" : "the app's rows")}", 1, (_, n) => n + 1);
                        Note(writer, $"{level}: {string.Join(" | ", writes.Select(w => $"[{w.Savepoint}] {w.Sql}"))} -> {e.SqlState} ({Where(e)}), retried");
                        await RunAsync(connection, "rollback");
                        // Sent again after a pause growing with each try, jittered, so writers that collided don't collide again.
                        await Task.Delay(random.Next(5, 20 * Math.Min(attempt + 1, 10)), Ct);
                    }
                    catch (PostgresException e)
                    {
                        Note(writer, $"{level}: {string.Join(" | ", writes.Select(w => $"[{w.Savepoint}] {w.Sql}"))} -> {e.SqlState} {e.MessageText} ({Where(e)})");
                        var activity = string.Join("\n  ", await LinesOwnerAsync("""
                            select a.pid || ' blocked by ' || pg_blocking_pids(a.pid)::text || ' ' || coalesce(a.wait_event_type || '/' || a.wait_event, 'running')
                              || ' xact ' || coalesce((now() - a.xact_start)::text, '-') || ': ' || left(regexp_replace(a.query, '\s+', ' ', 'g'), 200)
                            from pg_stat_activity a where a.datname = current_database() and a.pid <> pg_backend_pid() and a.state <> 'idle'
                            """));
                        throw new InvalidOperationException($"writer {writer} refused after {attempt} retries: {e.SqlState} {e.MessageText} ({Where(e)})\ncontext: {e.Where}\nactivity:\n  {activity}\n{Recent()}", e);
                    }
                }
            }
        }

        // The only waits allowed: on a copy the writer may be emptying (it asks for update, having found no other posting of it
        // untouched) or on one being emptied (it waits on the one that did). A wait on a copy with a posting untouched since before
        // that emptying began fails the test; each judged by when the watcher first saw each posting untouched, against the start
        // of the statement asking for update, or of the transaction holding it so. Seen twice running, a tenth of a second apart.
        async Task WatchAsync()
        {
            var firstSeen = new Dictionary<string, DateTimeOffset>(StringComparer.Ordinal);
            var suspected = new HashSet<string>(StringComparer.Ordinal);
            var counted = new HashSet<string>(StringComparer.Ordinal);
            while (!stop.IsCancellationRequested)
            {
                var untouched = new Dictionary<string, List<string>>(StringComparer.Ordinal);
                foreach (var line in await LinesOwnerAsync($"""
                    select clock_timestamp()::text || '|' || p.word::text || '|' || p.scope || ' ' || p.term || '|' || p.key::text || '|' || p.field || '|' || p.xmin::text
                    from levee_search_{generation}_terms p where p.term like 'race%' and p.xmax = '0'::xid
                    """))
                {
                    var parts = line.Split('|');
                    var posting = string.Join('|', parts[1..]);
                    firstSeen.TryAdd(posting, DateTimeOffset.Parse(parts[0], System.Globalization.CultureInfo.InvariantCulture));
                    (untouched.TryGetValue(parts[1], out var list) ? list : untouched[parts[1]] = []).Add(posting);
                }
                var now = new HashSet<string>(StringComparer.Ordinal);
                foreach (var line in await LinesOwnerAsync($"""
                    select a.pid::text || '|' || l.mode || '|' || a.query_start::text || '|' || h.pid::text || '|' || h.xact_start::text || '|' || w.id::text
                      || '|' || pg_catalog.left(pg_catalog.regexp_replace(h.query, '\s+', ' ', 'g'), 120) || '|' || w.scope || ' ' || w.term
                    from pg_locks l
                    join pg_stat_activity a on a.pid = l.pid
                    join levee_search_{generation}_words w on w.ctid = format('(%s,%s)', l.page, l.tuple)::tid
                    join pg_locks x on x.pid = l.pid and not x.granted and x.locktype = 'transactionid'
                    join pg_locks hx on hx.locktype = 'transactionid' and hx.transactionid = x.transactionid and hx.granted
                    join pg_stat_activity h on h.pid = hx.pid
                    where l.locktype = 'tuple' and l.relation = 'levee_search_{generation}_words'::regclass and l.mode <> 'SIReadLock'
                    """))
                {
                    var parts = line.Split('|');
                    var pid = int.Parse(parts[0], System.Globalization.CultureInfo.InvariantCulture);
                    if (!untouched.TryGetValue(parts[5], out var postings) || !levelOf.TryGetValue(pid, out var level) || level != "read committed")
                    {
                        continue;
                    }
                    // A tuple lock asked for update is the removal deciding; one asked for key share waits on a removal holding it.
                    var deciding = parts[1] == "AccessExclusiveLock";
                    var began = DateTimeOffset.Parse(deciding ? parts[2] : parts[4], System.Globalization.CultureInfo.InvariantCulture);
                    var before = postings.Where(p => firstSeen[p] < began).ToList();
                    var wait = $"pid {pid} ({(deciding ? "emptying, from" : $"behind pid {parts[3]}'s emptying ({parts[6]}), from")} {began:HH:mm:ss.fff}, asking {parts[1]}) on copy {parts[5]} of '{parts[7]}'";
                    if (before.Count == 0)
                    {
                        counted.Add(wait);
                        continue;
                    }
                    var flagged = $"{wait}, untouched since before it: {string.Join(", ", before)}";
                    now.Add(flagged);
                    if (suspected.Contains(flagged))
                    {
                        waits.Add(flagged);
                    }
                }
                suspected = now;
                allowed = counted.Count;
                // Any writer waiting on a row of Levee's tables at all, whatever for.
                foreach (var line in await LinesOwnerAsync("""
                    select l.pid::text || ' ' || l.relation::regclass::text || ' (' || l.page || ',' || l.tuple || ') ' || l.mode
                    from pg_locks l where l.locktype = 'tuple' and l.mode <> 'SIReadLock' and l.relation::regclass::text like 'levee\_search\_%'
                      and exists (select 1 from pg_locks x where x.pid = l.pid and not x.granted)
                    """))
                {
                    leveeWaits.Add(line);
                }
                try
                {
                    await Task.Delay(100, stop.Token);
                }
                catch (OperationCanceledException)
                {
                }
            }
        }

        // Where a refusal came from: Levee's trigger (its function named in the context) or the app's own statement.
        static string Where(PostgresException e) => e.Where is { Length: > 0 } where && where.Contains("levee_search_", StringComparison.Ordinal)
            ? "in Levee's search: " + System.Text.RegularExpressions.Regex.Match(where, @"levee_search_\w+").Value
            : "in the app's statement";

        string Recent() => string.Join("\n", recent.OrderBy(r => r.Key).Select(r =>
        {
            lock (r.Value)
            {
                return $"writer {r.Key}:\n  " + string.Join("\n  ", r.Value);
            }
        }));

        var watching = searched ? Task.Run(WatchAsync, Ct) : Task.CompletedTask;
        var fill = filling ? postgres.ExecuteAsync(LeveeSchema.FillSearch()) : Task.CompletedTask;
        try
        {
            await Task.WhenAll(Enumerable.Range(0, writers).Select(i => Task.Run(() => WriterAsync(i), Ct)));
            await fill;
        }
        finally
        {
            await stop.CancelAsync();
            await watching;
        }

        var total = writers * transactions;
        string Times(IEnumerable<double> times)
        {
            var ordered = times.Order().ToArray();
            return ordered.Length == 0 ? "" : $"p50 {ordered[ordered.Length / 2]:F1} ms, p99 {ordered[(int)(ordered.Length * 0.99)]:F1} ms, longest {ordered[^1]:F0} ms";
        }
        var statements = "; statements " + Times(durations.Select(d => d.Ms))
            + (real ? $" (single rows {Times(durations.Where(d => !d.Bulk).Select(d => d.Ms))}; rewrites of 20 to 100 rows {Times(durations.Where(d => d.Bulk).Select(d => d.Ms))})" : "")
            + string.Concat(levels.Select(l =>
            $"\n  {l}: {transactionsAt.GetValueOrDefault(l)} transactions, statements {Times(durations.Where(d => d.Level == l).Select(d => d.Ms))}; contention per 1,000: "
            + (contention.Where(c => c.Key.StartsWith(l + "|", StringComparison.Ordinal)).OrderBy(c => c.Key, StringComparer.Ordinal)
                .Select(c => $"{c.Key[(l.Length + 1)..]} {c.Value * 1000.0 / Math.Max(1, transactionsAt.GetValueOrDefault(l)):F1}") is var byLevel && byLevel.Any() ? string.Join(", ", byLevel) : "none")));
        var counts = string.Join(", ", contention.GroupBy(c => c.Key[(c.Key.IndexOf('|', StringComparison.Ordinal) + 1)..]).OrderBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => $"{g.Key} {g.Sum(c => c.Value) * 1000.0 / total:F1}"));
        var label = $"seed {seed}, {writers} writers, {words} words, filling {filling}, {(searched ? "searched" : "unsearched")}, {shape}";
        var drift = searched ? await DriftAsync(table) : "";
        Assert.True(drift.Length == 0 && waits.IsEmpty,
            $"{label}: {drift}{(waits.IsEmpty ? "" : "\nwaited on a copy not being emptied: " + string.Join("; ", waits.Distinct()))}\n{Recent()}");
        var report = $"RACE {label}: {total} transactions; contention per 1,000: {(counts.Length == 0 ? "none" : counts)}{statements}; {allowed} waits on a copy being emptied, {leveeWaits.Distinct().Count()} waits seen on Levee's tables{(leveeWaits.IsEmpty ? "" : " (" + string.Join(", ", leveeWaits.Select(w => w.Split(' ')[1]).Distinct().Order(StringComparer.Ordinal)) + ")")}";
        TestContext.Current.TestOutputHelper?.WriteLine(report);
        if (Environment.GetEnvironmentVariable("LEVEE_SEARCH_RACE_LOG") is { Length: > 0 } log)
        {
            await File.AppendAllTextAsync(log, report + Environment.NewLine, Ct);
        }
    }

    /// <summary>
    /// A thousand rows held, or one more, spread across the table: the fill passes over a thousand at most, waits saying so, and
    /// fills the rest once they're let go.
    /// </summary>
    [Theory]
    [InlineData(1000)]
    [InlineData(1001)]
    public async Task At_most_a_thousand_held_rows_are_passed_over_and_the_rest_filled_once_let_go(int held)
    {
        var table = held == 1000 ? FillBoundRows.Table : FillBoundMoreRows.Table;
        var keys = await FillingAsync(table, held == 1000 ? Model<FillBoundRows>() : Model<FillBoundMoreRows>());
        var holding = keys.Where((_, i) => i % 10 == 0).Take(held).ToList();
        await using var holder = await OpenAsync("t1");
        await RunAsync(holder, $"""select 1 from {table} where "Id" = any (array[{string.Join(", ", holding.Select(k => $"'{k}'::uuid"))}]) for update""");

        await using var fill = new NpgsqlConnection(postgres.Owner);
        await fill.OpenAsync(Ct);
        var notices = new List<string>();
        fill.Notice += (_, e) => notices.Add(e.Notice.MessageText);
        var filling = new NpgsqlCommand(LeveeSchema.FillSearch(), fill) { CommandTimeout = 0 }.ExecuteNonQueryAsync(Ct);
        await UntilAsync($"select count(*) from levee_search_index where relation = '{table}'::regclass and cardinality(passed) = 1000");
        await Task.Delay(500, Ct);
        var passed = await postgres.CountAsync($"select max(cardinality(passed))::bigint from levee_search_index where relation = '{table}'::regclass");
        await RunAsync(holder, "commit");
        await filling;

        Assert.Equal(1000, passed);
        Assert.Contains(notices, n => n.Contains("as many as it will", StringComparison.Ordinal));
        Assert.Equal("ready", await postgres.TextAsync($"select state from levee_search_index where relation = '{table}'::regclass"));
        Assert.Equal("", await DriftAsync(table));
    }

    /// <summary>
    /// Two writers, both snapshots taken first, their writes interleaved one by one, then each committed: a wait past a few seconds
    /// fails the test. Under serializable, a transaction Postgres refuses as a read/write dependency (40001, its reads of Levee's
    /// tables shared) is sent again alone, as a job would.
    /// </summary>
    private async Task InterleavedAsync(string tenant, System.Data.IsolationLevel isolation, string[] first, string[] second)
    {
        await using var a = await OpenAsync(tenant, isolation);
        await using var b = await OpenAsync(tenant, isolation);
        var writers = new[] { (Connection: a, Writes: first), (Connection: b, Writes: second) };
        var refused = new bool[2];
        async Task StepAsync(int writer, string sql)
        {
            if (refused[writer])
            {
                return;
            }
            try
            {
                await RunAsync(writers[writer].Connection, sql);
            }
            catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.SerializationFailure && isolation == System.Data.IsolationLevel.Serializable)
            {
                refused[writer] = true;
                await RunAsync(writers[writer].Connection, "rollback");
            }
        }
        await StepAsync(0, "select 1");
        await StepAsync(1, "select 1");
        for (var i = 0; i < Math.Max(first.Length, second.Length); i++)
        {
            for (var writer = 0; writer < 2; writer++)
            {
                if (i < writers[writer].Writes.Length)
                {
                    await StepAsync(writer, writers[writer].Writes[i]);
                }
            }
        }
        await StepAsync(0, "commit");
        await StepAsync(1, "commit");
        for (var writer = 0; writer < 2; writer++)
        {
            if (refused[writer])
            {
                await using var again = await OpenAsync(tenant, isolation);
                foreach (var sql in writers[writer].Writes)
                {
                    await RunAsync(again, sql);
                }
                await RunAsync(again, "commit");
            }
        }
    }

    /// <summary>Two writers giving a scope a new word at once, both committed: two copies of it, each named by one row. Their keys, the row naming the lower copy first.</summary>
    private async Task<(string Lower, string Other)> TwoCopiesAsync(string tenant, string word)
    {
        var (one, two) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        await using (var a = await OpenAsync(tenant))
        await using (var b = await OpenAsync(tenant))
        {
            await RunAsync(a, Insert(one, tenant, word));
            await RunAsync(b, Insert(two, tenant, word));
            await RunAsync(a, "commit");
            await RunAsync(b, "commit");
        }
        var generation = await GenerationAsync();
        var keys = await LinesOwnerAsync($"""
            select p.key::text from levee_search_{generation}_terms p where p.scope = '{tenant}' and p.term = '{word}' order by p.word
            """);
        Assert.Equal(2, await postgres.CountAsync($"select count(*) from levee_search_{generation}_words where scope = '{tenant}' and term = '{word}'"));
        return (keys[0], keys[1]);
    }

    private async Task<List<string>> LinesOwnerAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(postgres.Owner);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        var lines = new List<string>();
        while (await reader.ReadAsync(Ct))
        {
            lines.Add(reader.GetString(0));
        }
        return lines;
    }

    /// <summary>
    /// An app's transaction changing two rows of one batch of the fill, in either order, while the fill runs: it commits without an
    /// error, and once the fill is ready what's kept is a fresh fill.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_transaction_writing_two_rows_of_one_fill_batch_commits_and_the_fill_gives_way(bool laterFirst)
    {
        var table = laterFirst ? FillOrderRows.Table : FillRows.Table;
        var keys = await FillingAsync(table, laterFirst ? Model<FillOrderRows>() : Model<FillRows>());
        var (first, second) = laterFirst ? (keys[1600], keys[1500]) : (keys[1500], keys[1600]);

        await using var app = await OpenAsync("t1");
        await RunAsync(app, $"""update {table} set "Name" = 'Firstxq Changed' where "Id" = '{first}'""");
        var filling = postgres.ExecuteAsync(LeveeSchema.FillSearch());
        await UntilAsync($"select count(*) from levee_search_index where relation = '{table}'::regclass and cursor >= '{keys[1999]}'");
        await RunAsync(app, $"""update {table} set "Name" = 'Secondxq Changed' where "Id" = '{second}'""");
        await RunAsync(app, "commit");
        await filling;

        Assert.Equal("ready", await postgres.TextAsync($"select state from levee_search_index where relation = '{table}'::regclass"));
        Assert.Equal("", await DriftAsync(table));
    }

    /// <summary>
    /// A row an open transaction holds for a long time: the fill fills every other row, says it's waiting, and waits holding no
    /// lock and no old snapshot, nor spinning; once the row is let go it's filled and the search is ready.
    /// </summary>
    [Fact]
    public async Task A_row_held_for_long_is_passed_over_and_the_fill_finishes_the_rest_then_waits_quietly()
    {
        var keys = await FillingAsync(FillHeldRows.Table, Model<FillHeldRows>());
        var held = keys[700];
        await using var holder = await OpenAsync("t1");
        await RunAsync(holder, $"""select 1 from {FillHeldRows.Table} where "Id" = '{held}' for update""");

        await using var fill = new NpgsqlConnection(postgres.Owner);
        await fill.OpenAsync(Ct);
        var notices = new List<string>();
        fill.Notice += (_, e) => notices.Add(e.Notice.MessageText);
        var pid = (int)(await new NpgsqlCommand("select pg_backend_pid()", fill).ExecuteScalarAsync(Ct))!;
        var filling = new NpgsqlCommand(LeveeSchema.FillSearch(), fill) { CommandTimeout = 0 }.ExecuteNonQueryAsync(Ct);
        await UntilAsync($"select count(*) from levee_search_index where relation = '{FillHeldRows.Table}'::regclass and passed = array['{held}']");
        await Task.Delay(3000, Ct);
        var generation = await postgres.TextAsync($"select id from levee_search_index where relation = '{FillHeldRows.Table}'::regclass");
        var filled = await postgres.CountAsync($"select count(distinct key) from levee_search_{generation}_terms");
        // Asleep nearly every time it's looked at: it waits by pausing, not by trying again and again.
        var asleep = 0;
        for (var look = 0; look < 20; look++)
        {
            asleep += (int)await postgres.CountAsync($"select count(*) from pg_stat_activity where pid = {pid} and wait_event = 'PgSleep'");
            await Task.Delay(100, Ct);
        }
        var quiet = await postgres.TextAsync($"""
            select coalesce(wait_event, '') || '|' || (now() - xact_start < interval '2 seconds')::text
            from pg_stat_activity where pid = {pid}
            """);
        await RunAsync(holder, "commit");
        await filling;

        Assert.Equal(keys.Count - 1, filled);
        Assert.Equal("PgSleep|true", quiet);
        Assert.InRange(asleep, 16, 20);
        Assert.Contains(notices, n => n.Contains("waits for them", StringComparison.Ordinal));
        Assert.Equal("ready", await postgres.TextAsync($"select state from levee_search_index where relation = '{FillHeldRows.Table}'::regclass"));
        Assert.Equal("", await DriftAsync(FillHeldRows.Table));
    }

    /// <summary>
    /// Two rows the fill passes over: one let go unwritten, one deleted before the fill comes back to it; and the fill killed while
    /// they're outstanding, then run again. Once ready, the first is kept and nothing of the second.
    /// </summary>
    [Fact]
    public async Task Rows_passed_over_then_let_go_unwritten_or_deleted_across_a_killed_fill_are_kept_exactly()
    {
        var keys = await FillingAsync(FillRestartRows.Table, Model<FillRestartRows>());
        var (unwritten, deleted) = (keys[300], keys[1300]);
        await using var one = await OpenAsync("t1");
        await RunAsync(one, $"""select 1 from {FillRestartRows.Table} where "Id" = '{unwritten}' for update""");
        await using var two = await OpenAsync("t1");
        await RunAsync(two, $"""select 1 from {FillRestartRows.Table} where "Id" = '{deleted}' for update""");

        await using var fill = new NpgsqlConnection(postgres.Owner);
        await fill.OpenAsync(Ct);
        var pid = (int)(await new NpgsqlCommand("select pg_backend_pid()", fill).ExecuteScalarAsync(Ct))!;
        var filling = new NpgsqlCommand(LeveeSchema.FillSearch(), fill) { CommandTimeout = 0 }.ExecuteNonQueryAsync(Ct);
        await UntilAsync($"""
            select count(*) from levee_search_index where relation = '{FillRestartRows.Table}'::regclass
              and passed @> array['{unwritten}', '{deleted}'] and cursor >= '{keys[^1]}'
            """);
        await postgres.ExecuteAsync($"select pg_terminate_backend({pid})");
        await Assert.ThrowsAnyAsync<Exception>(() => filling);
        await RunAsync(two, $"""delete from {FillRestartRows.Table} where "Id" = '{deleted}'""");
        await RunAsync(two, "commit");
        await RunAsync(one, "commit");

        Assert.Equal("filling", await postgres.TextAsync($"select state from levee_search_index where relation = '{FillRestartRows.Table}'::regclass"));
        await postgres.ExecuteAsync(LeveeSchema.FillSearch());

        Assert.Equal("ready", await postgres.TextAsync($"select state from levee_search_index where relation = '{FillRestartRows.Table}'::regclass"));
        Assert.Equal("", await DriftAsync(FillRestartRows.Table));
        Assert.Equal("", await SearchAnalyzeTests.UnanalyzedAsync(postgres.Owner, FillRestartRows.Table));
    }

    private IReadOnlyModel Model<TDb>() where TDb : DbContext
    {
        using var db = (TDb)Activator.CreateInstance(typeof(TDb), new DbContextOptionsBuilder<TDb>().UseNpgsql(postgres.Owner).Options)!;
        return db.GetService<IDesignTimeModel>().Model;
    }

    /// <summary>A table of 12,000 rows in scope t1, its search installed and left filling: its keys in order.</summary>
    private async Task<List<string>> FillingAsync(string table, IReadOnlyModel model)
    {
        await postgres.ExecuteAsync($"""
            create table {table} ("Id" uuid primary key, "Tenant" text not null, "Name" text not null);
            {LeveeSchema.Isolation(table, "Tenant")}
            insert into {table} select gen_random_uuid(), 't1', 'Filled Person' || (g % 500) from generate_series(1, 12000) g;
            {LeveeSchema.DeclaredSearch(model)}
            """);
        Assert.Equal("filling", await postgres.TextAsync($"select state from levee_search_index where relation = '{table}'::regclass"));
        var keys = new List<string>();
        await using var connection = new NpgsqlConnection(postgres.Owner);
        await connection.OpenAsync(Ct);
        await using var read = new NpgsqlCommand($"""select set_config('levee.platform', 'on', false); select "Id"::text from {table} order by "Id" """, connection);
        await using var reader = await read.ExecuteReaderAsync(Ct);
        await reader.NextResultAsync(Ct);
        while (await reader.ReadAsync(Ct))
        {
            keys.Add(reader.GetString(0));
        }
        return keys;
    }

    private async Task UntilAsync(string countSql)
    {
        for (var i = 0; i < 600; i++)
        {
            if (await postgres.CountAsync(countSql) > 0)
            {
                return;
            }
            await Task.Delay(100, Ct);
        }
        Assert.Fail($"never: {countSql}; " + await postgres.TextAsync("select string_agg(relation::regclass::text || ' ' || state || ' ' || coalesce(cursor, '-') || ' ' || passed::text, '; ') from levee_search_index"));
    }

    /// <summary>
    /// Two writers at once in <paramref name="isolation"/>, both snapshots taken before either writes: the first's write, then the
    /// second's, which may wait on it; the first commits, then the second. Contention (a serialization failure, a deadlock, a lock
    /// waited on past its bound) is sent again in a new transaction, as a job would; any other refusal fails the test.
    /// </summary>
    private async Task RaceAsync(string tenant, System.Data.IsolationLevel isolation, string first, string second)
    {
        await using var a = await OpenAsync(tenant, isolation);
        await using var b = await OpenAsync(tenant, isolation);
        await RunAsync(a, "select count(*) from contacts");
        await RunAsync(b, "select count(*) from contacts");
        var firstWrite = await Contended(RunAsync(a, first));
        var secondWrite = Contended(RunAsync(b, second));
        await Task.WhenAny(secondWrite, Task.Delay(1000, Ct));
        await FinishAsync(a, firstWrite, first);
        await FinishAsync(b, await secondWrite, second);

        static async Task<bool> Contended(Task write)
        {
            try
            {
                await write;
                return false;
            }
            catch (PostgresException e) when (e.SqlState is PostgresErrorCodes.SerializationFailure or PostgresErrorCodes.DeadlockDetected or PostgresErrorCodes.LockNotAvailable)
            {
                return true;
            }
        }
        async Task FinishAsync(NpgsqlConnection connection, bool contended, string sql)
        {
            for (var attempt = 0; attempt < 5; attempt++)
            {
                if (!contended)
                {
                    try
                    {
                        await RunAsync(connection, "commit");
                        return;
                    }
                    catch (PostgresException e) when (e.SqlState is PostgresErrorCodes.SerializationFailure or PostgresErrorCodes.DeadlockDetected)
                    {
                    }
                }
                await RunAsync(connection, "rollback");
                await RunAsync(connection, $"begin isolation level {Level(isolation)}; select set_config('levee.scope', '{tenant}', true); set local lock_timeout = '10s'");
                contended = await Contended(RunAsync(connection, sql));
            }
            Assert.Fail($"still contended after retries: {sql}");
        }
    }

    private static string Level(System.Data.IsolationLevel isolation) => isolation switch
    {
        System.Data.IsolationLevel.RepeatableRead => "repeatable read",
        System.Data.IsolationLevel.Serializable => "serializable",
        _ => "read committed",
    };

    /// <summary>
    /// What's wrong with what's kept of <paramref name="table"/>, as the owner reads it: a posting naming no live copy, a copy with no
    /// posting, and any posting or identifier other than a fresh fill of the rows as they are would hold. Empty when exact.
    /// </summary>
    private async Task<string> DriftAsync(string table = "contacts")
    {
        await using var connection = new NpgsqlConnection(postgres.Owner);
        await connection.OpenAsync(Ct);
        await RunAsync(connection, "select set_config('levee.platform', 'on', false)");
        string generation, key, scope;
        string[] numbers, kinds, columns;
        await using (var read = new NpgsqlCommand($"""
            select id::text, key_column, scope_column, numbers::text[], kinds, columns from levee_search_index where relation = '{table}'::regclass and state = 'ready'
            """, connection))
        await using (var reader = await read.ExecuteReaderAsync(Ct))
        {
            if (!await reader.ReadAsync(Ct))
            {
                return $"{table}: no ready generation";
            }
            (generation, key, scope) = (reader.GetString(0), reader.GetString(1), reader.GetString(2));
            (numbers, kinds, columns) = (reader.GetFieldValue<string[]>(3), reader.GetFieldValue<string[]>(4), reader.GetFieldValue<string[]>(5));
        }
        var fields = numbers.Select((n, i) => (Number: n, Kind: kinds[i], Column: columns[i])).ToList();
        bool loose;
        await using (var probe = new NpgsqlCommand($"select to_regclass('levee_search_{generation}_loose') is not null", connection))
        {
            loose = (bool)(await probe.ExecuteScalarAsync(Ct))!;
        }
        var words = string.Join(" union all ", fields.Where(f => f.Kind == "words").Select(f =>
            $"""select coalesce(r."{scope}"::text, '') s, t, {f.Number}::smallint f, r."{key}"::text k from {table} r cross join unnest(levee_search_words(r."{f.Column}")) t"""));
        var identifiers = string.Join(" union all ", fields.Where(f => f.Kind != "words").Select(f =>
            $"""select coalesce(r."{scope}"::text, '') s, {f.Number}::smallint f, levee_search_identifier('{f.Kind}', r."{f.Column}") v, r."{key}"::text k from {table} r where levee_search_identifier('{f.Kind}', r."{f.Column}") is not null"""));
        var checks = new List<(string Label, string Sql)>
        {
            ("postings naming no live copy", $"select count(*) from levee_search_{generation}_terms p where not exists (select 1 from levee_search_{generation}_words w where w.scope = p.scope and w.term = p.term and w.id = p.word)"),
            ("copies with no posting, not recorded loose", $"select count(*) from levee_search_{generation}_words w where not exists (select 1 from levee_search_{generation}_terms p where p.scope = w.scope and p.term = w.term and p.word = w.id)"
                + (loose ? $" and not exists (select 1 from levee_search_{generation}_loose o where o.id = w.id)" : "")),
            ("postings other than a fresh fill's", $"select count(*) from ((select s, t, f, k from ({words}) e except select scope, term, field, key::text from levee_search_{generation}_terms) union all (select scope, term, field, key::text from levee_search_{generation}_terms except select s, t, f, k from ({words}) e)) d"),
        };
        if (identifiers.Length > 0)
        {
            checks.Add(("identifiers other than a fresh fill's", $"select count(*) from ((select s, f, v, k from ({identifiers}) e except select scope, field, value, key::text from levee_search_{generation}_keys) union all (select scope, field, value, key::text from levee_search_{generation}_keys except select s, f, v, k from ({identifiers}) e)) d"));
        }
        var wrong = new List<string>();
        foreach (var (label, sql) in checks)
        {
            await using var count = new NpgsqlCommand(sql, connection);
            var n = (long)(await count.ExecuteScalarAsync(Ct))!;
            if (n > 0)
            {
                wrong.Add($"{n} {label}");
            }
        }
        return string.Join("; ", wrong);
    }

    private async Task<NpgsqlConnection> OpenAsync(string tenant, System.Data.IsolationLevel isolation = System.Data.IsolationLevel.ReadCommitted)
    {
        var connection = new NpgsqlConnection(postgres.App);
        await connection.OpenAsync(Ct);
        // A wait past a few seconds fails the write: where a test proves none happens, that's its failure.
        await RunAsync(connection, $"begin isolation level {Level(isolation)}; select set_config('levee.scope', '{tenant}', true); set local lock_timeout = '3s'");
        return connection;
    }

    private static async Task RunAsync(NpgsqlConnection connection, string sql)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(Ct);
    }
}

internal sealed class FillRows(DbContextOptions<FillRows> options) : RefusedDb(options, Table)
{
    public const string Table = "fill_rows";
}

internal sealed class FillOrderRows(DbContextOptions<FillOrderRows> options) : RefusedDb(options, Table)
{
    public const string Table = "fill_order_rows";
}

internal sealed class FillHeldRows(DbContextOptions<FillHeldRows> options) : RefusedDb(options, Table)
{
    public const string Table = "fill_held_rows";
}

internal sealed class FillRestartRows(DbContextOptions<FillRestartRows> options) : RefusedDb(options, Table)
{
    public const string Table = "fill_restart_rows";
}

internal sealed class FillRaceRows(DbContextOptions<FillRaceRows> options) : RefusedDb(options, Table)
{
    public const string Table = "fill_race_rows";
}

internal sealed class FillRaceOddRows(DbContextOptions<FillRaceOddRows> options) : RefusedDb(options, Table)
{
    public const string Table = "fill_race_odd_rows";
}

internal sealed class FillBoundRows(DbContextOptions<FillBoundRows> options) : RefusedDb(options, Table)
{
    public const string Table = "fill_bound_rows";
}

internal sealed class FillBoundMoreRows(DbContextOptions<FillBoundMoreRows> options) : RefusedDb(options, Table)
{
    public const string Table = "fill_bound_more_rows";
}
