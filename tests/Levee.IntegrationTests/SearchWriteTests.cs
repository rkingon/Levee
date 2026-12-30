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
    /// Several writers at once over a vocabulary of a few words, each transaction at read committed, repeatable read or serializable,
    /// some writes inside savepoints rolled back or released, some transactions rolled back, contention retried. After it every
    /// posting names a live copy, every copy has a posting, and what's kept is what a fresh fill of the rows would hold.
    /// </summary>
    [Fact]
    public async Task Writers_at_every_isolation_with_savepoints_and_rollbacks_leave_exactly_what_a_fresh_fill_holds()
    {
        await TablesAsync();
        var scopes = new[] { NewTenant(), NewTenant() };
        string[] vocabulary = ["ankaxq", "bolixq", "cerexq", "dunoxq", "elmaxq"];
        string Phrase(Random r) => string.Join(" ", Enumerable.Range(0, 1 + r.Next(2)).Select(_ => vocabulary[r.Next(vocabulary.Length)]));
        var ids = Enumerable.Range(0, 40).Select(_ => Guid.CreateVersion7()).ToArray();
        await postgres.ExecuteAsync("select set_config('levee.platform', 'on', false);" + string.Join(";", ids.Select((id, i) => Insert(id, scopes[i % 2], Phrase(new Random(i)), note: i % 3 == 0 ? "notexq" : null))));
        string Some(Random r) => $"'{ids[r.Next(ids.Length)]}'";
        string Write(Random r) => r.Next(7) switch
        {
            0 => $"""update contacts set "Name" = '{Phrase(r)}' where "Id" = {Some(r)}""",
            1 => $"""update contacts set "Note" = {(r.Next(2) == 0 ? "null" : $"'{Phrase(r)}'")} where "Id" = {Some(r)}""",
            2 => $"""delete from contacts where "Id" = {Some(r)}""",
            3 => Insert(Guid.CreateVersion7(), scopes[r.Next(2)], Phrase(r)),
            4 => $"""update contacts set "Tenant" = '{scopes[r.Next(2)]}' where "Id" = {Some(r)}""",
            5 => $"""update contacts set "Name" = '{Phrase(r)}' where "Tenant" = '{scopes[r.Next(2)]}' and "Name" like '%{vocabulary[r.Next(vocabulary.Length)]}%'""",
            _ => $"""update contacts set "Id" = gen_random_uuid() where "Id" = {Some(r)}""",
        };
        var levels = new[] { "read committed", "repeatable read", "serializable" };
        var retried = 0;
        async Task WriterAsync(int seed)
        {
            var random = new Random(seed);
            await using var connection = new NpgsqlConnection(postgres.App);
            await connection.OpenAsync(Ct);
            for (var t = 0; t < 1000; t++)
            {
                var level = levels[random.Next(levels.Length)];
                var writes = Enumerable.Range(0, 1 + random.Next(3)).Select(_ => (Sql: Write(random), Savepoint: random.Next(5))).ToList();
                var commit = random.Next(6) != 0;
                for (var attempt = 0; ; attempt++)
                {
                    try
                    {
                        await RunAsync(connection, $"begin isolation level {level}; select set_config('levee.platform', 'on', true); set local lock_timeout = '5s'");
                        foreach (var (sql, savepoint) in writes)
                        {
                            await RunAsync(connection, savepoint switch
                            {
                                0 => $"savepoint s; {sql}; rollback to savepoint s",
                                1 => $"savepoint s; {sql}; release savepoint s",
                                _ => sql,
                            });
                        }
                        await RunAsync(connection, commit ? "commit" : "rollback");
                        break;
                    }
                    catch (PostgresException e) when (e.SqlState is PostgresErrorCodes.SerializationFailure or PostgresErrorCodes.DeadlockDetected or PostgresErrorCodes.LockNotAvailable && attempt < 50)
                    {
                        Interlocked.Increment(ref retried);
                        await RunAsync(connection, "rollback");
                    }
                }
            }
        }
        await Task.WhenAll(Enumerable.Range(0, 6).Select(i => Task.Run(() => WriterAsync(1000 + i), Ct)));

        Assert.Equal("", await DriftAsync());
        TestContext.Current.SendDiagnosticMessage($"{retried} transactions retried");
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
            select coalesce(wait_event, '') || '|' || (now() - xact_start < interval '2 seconds')::text || '|' || (backend_xmin is null or age(backend_xmin) < 1000)::text
            from pg_stat_activity where pid = {pid}
            """);
        await RunAsync(holder, "commit");
        await filling;

        Assert.Equal(keys.Count - 1, filled);
        Assert.Equal("PgSleep|true|true", quiet);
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
        var words = string.Join(" union all ", fields.Where(f => f.Kind == "words").Select(f =>
            $"""select coalesce(r."{scope}"::text, '') s, t, {f.Number}::smallint f, r."{key}"::text k from {table} r cross join unnest(levee_search_words(r."{f.Column}")) t"""));
        var identifiers = string.Join(" union all ", fields.Where(f => f.Kind != "words").Select(f =>
            $"""select coalesce(r."{scope}"::text, '') s, {f.Number}::smallint f, levee_search_identifier('{f.Kind}', r."{f.Column}") v, r."{key}"::text k from {table} r where levee_search_identifier('{f.Kind}', r."{f.Column}") is not null"""));
        var checks = new List<(string Label, string Sql)>
        {
            ("postings naming no live copy", $"select count(*) from levee_search_{generation}_terms p where not exists (select 1 from levee_search_{generation}_words w where w.scope = p.scope and w.term = p.term and w.id = p.word)"),
            ("copies with no posting", $"select count(*) from levee_search_{generation}_words w where not exists (select 1 from levee_search_{generation}_terms p where p.scope = w.scope and p.term = w.term and p.word = w.id)"),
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
