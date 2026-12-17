using System.Net;
using System.Security.Cryptography;
using System.Text;
using Levee.EntityFrameworkCore;
using Levee.Generated;
using Levee.Http;
using Levee.Oxbow;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;
using NpgsqlTypes;
using Sample.Adapters;

namespace Levee.IntegrationTests;

/// <summary>
/// The idempotency keys and once markers keyed by their whole key's <c>ledger_key</c>, beside the holder's <c>holder_key</c>, as
/// the app's role sends their writers: a key of any length, its holder's too, claims, keeps and replays as a short one does,
/// each apart, and a row of another key under the same ledger key is neither claimed nor read.
/// </summary>
public sealed class HolderKeyTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Random bytes as base64: what pglz can't shrink below the 2,704 bytes an index entry holds.</summary>
    private static string Long(int bytes = 6000) => Convert.ToBase64String(RandomNumberGenerator.GetBytes(bytes));

    private static string NewTenant() => $"t{Guid.CreateVersion7():N}";

    /// <summary>A Host sending <see cref="PostApi"/>'s letters, done once, to <paramref name="wire"/>, as the app's role of <paramref name="app"/>'s database.</summary>
    internal static IHost OnceHost(string app, Func<IServiceProvider, NpgsqlDataSource> jobs, PostWire wire)
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration["Sample:BannedWords"] = "list";
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(app));
        builder.Services.AddDbContext<SampleDbContext>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));
        builder.Services.AddLeveeOperations(builder.Configuration);
        builder.Services.AddLeveePostgres<SampleDbContext>();
        builder.Services.AddLeveeOxbow(jobs);
        builder.Services.AddSingleton<IAccessPolicy, TenantAccess>();
        builder.Services.AddLeveeProvider<PostApi>(http => http.BaseAddress = new Uri("https://post.test/"), o => o.RetryDelay = TimeSpan.Zero)
            .AddHttpMessageHandler(() => new PostHandler())
            .ConfigurePrimaryHttpMessageHandler(() => wire);
        return builder.Build();
    }

    private static byte[] Expected(string holder)
    {
        var bytes = Encoding.UTF8.GetBytes(holder);
        return bytes.Length < 32 ? bytes : SHA256.HashData(bytes);
    }

    private const string Claim = "select levee_idempotency_claim('ada', 'notes.create', @key, '\\x01', true)::text";

    private const string ClaimAndKeep = "select levee_idempotency_claim('ada', 'notes.create', @key, '\\x01', true)::text, "
        + "levee_idempotency_complete('ada', 'notes.create', @key, @result, interval '1 day')";

    private const string OnceClaim = "select levee_once_claim(@scope, 'meter.charge', @key, null, null, interval '1 minute', null, null)";

    private const string OnceLand = "select levee_once_end((c ->> 'id')::uuid, (c ->> 'claim')::uuid, 'landed') from (" + OnceClaim + ") x(c)";

    /// <summary>The transaction's settings as the unit of work sets them, then <paramref name="sql"/>'s first value.</summary>
    private static async Task<object?> AsAsync(NpgsqlConnection connection, NpgsqlTransaction tx, string scope, string holder, bool every, bool platform,
        string sql, params (string Name, object? Value)[] values)
    {
        await using (var set = new NpgsqlCommand("select set_config('levee.scope', @s, true), set_config('levee.platform', @p, true), "
            + "set_config('levee.holder', @h, true), set_config('levee.holders', @e, true), set_config('statement_timeout', '20s', true)", connection, tx))
        {
            set.Parameters.AddWithValue("s", scope);
            set.Parameters.AddWithValue("p", platform ? "on" : "off");
            set.Parameters.AddWithValue("h", holder);
            set.Parameters.AddWithValue("e", every ? "any" : "");
            await set.ExecuteNonQueryAsync(Ct);
        }
        await using var command = new NpgsqlCommand(sql, connection, tx);
        foreach (var (name, value) in values)
        {
            command.Parameters.Add(new NpgsqlParameter(name, NpgsqlDbType.Text) { Value = value ?? DBNull.Value });
        }
        var answer = await command.ExecuteScalarAsync(Ct);
        return answer is DBNull ? null : answer;
    }

    private static async Task<object?> AppAsync(string app, string scope, string holder, string sql, bool every = false, bool platform = false,
        params (string Name, object? Value)[] values)
    {
        await using var connection = new NpgsqlConnection(app);
        await connection.OpenAsync(Ct);
        await using var tx = await connection.BeginTransactionAsync(Ct);
        var answer = await AsAsync(connection, tx, scope, holder, every, platform, sql, values);
        await tx.CommitAsync(Ct);
        return answer;
    }

    private async Task<byte[]> KeyOfAsync(string table, string scope, string holder)
    {
        await using var connection = new NpgsqlConnection(postgres.Owner);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand($"select holder_key from {table} where scope = @s and holder = @h", connection);
        command.Parameters.AddWithValue("s", scope);
        command.Parameters.AddWithValue("h", holder);
        return (byte[])(await command.ExecuteScalarAsync(Ct))!;
    }

    [Fact]
    public async Task A_holders_key_is_its_own_bytes_under_32_of_them_and_their_sha256_from_32_on()
    {
        string[] holders = ["", "agent:1", @"a\b\\c", @"\101", "\\x41", "é漢🙂", new('x', 31), new('x', 32), "é" + new string('x', 30), Long()];
        foreach (var holder in holders)
        {
            var tenant = NewTenant();
            await AppAsync(postgres.App, tenant, holder, Claim, values: ("key", "k"));
            await AppAsync(postgres.App, tenant, holder, OnceClaim, values: [("scope", tenant), ("key", "e")]);

            Assert.Equal(Expected(holder), await KeyOfAsync("levee_idempotency", tenant, holder));
            Assert.Equal(Expected(holder), await KeyOfAsync("levee_once", tenant, holder));
        }

        // Written past the writers, by the owner: a key given is the holder's all the same, and follows its holder.
        var owned = NewTenant();
        await postgres.ExecuteAsync($"""
            insert into levee_idempotency (scope, holder, holder_key, subject, operation, key, input_hash, expires_at)
              values ('{owned}', 'agent:1', '\x00', 'ada', 'notes.create', 'k', '\x01', 'infinity');
            """);
        Assert.Equal(Expected("agent:1"), await KeyOfAsync("levee_idempotency", owned, "agent:1"));
        await postgres.ExecuteAsync($"update levee_idempotency set holder = 'agent:2' where scope = '{owned}'");
        Assert.Equal(Expected("agent:2"), await KeyOfAsync("levee_idempotency", owned, "agent:2"));

        // The whole key's likewise: a ledger key given is the row's all the same, and follows each part of its key.
        await postgres.ExecuteAsync($"""
            insert into levee_once (id, scope, holder, every_holder, effect, key, state, at, ledger_key)
              values (gen_random_uuid(), '{owned}', 'agent:1', false, 'meter.charge', 'e', 'pending', now(), '\x00');
            update levee_idempotency set ledger_key = '\x00' where scope = '{owned}';
            """);
        const string ledgerKeys = """
            select count(*) from levee_idempotency i where i.scope = $1 and i.ledger_key = levee_ledger_key(i.scope, i.subject, i.operation, i.key, i.holder)
            union all
            select count(*) from levee_once o where o.scope = $1 and o.ledger_key = levee_ledger_key(o.scope, o.holder, o.every_holder::text, o.effect, o.key)
            """;
        Assert.Equal(2L, await postgres.CountAsync($"select sum(c)::int8 from ({ledgerKeys}) x(c)", owned));
        await postgres.ExecuteAsync($"update levee_idempotency set subject = 'bob', operation = 'notes.edit', key = 'k2' where scope = '{owned}'");
        await postgres.ExecuteAsync($"update levee_once set holder = 'agent:2', every_holder = true, effect = 'meter.refund', key = 'e2' where scope = '{owned}'");
        Assert.Equal(2L, await postgres.CountAsync($"select sum(c)::int8 from ({ledgerKeys}) x(c)", owned));
    }

    /// <summary>On a database not in UTF-8, a short holder's key is its bytes as that database keeps them: no more room than 0.17.0's.</summary>
    [Fact]
    public async Task A_short_holders_key_takes_the_room_its_text_takes_in_a_database_not_in_utf8()
    {
        var name = $"holder_keys_latin1_{Guid.CreateVersion7():N}";
        await postgres.ExecuteAsync($"create database {name} template template0 encoding 'LATIN1' lc_collate 'C' lc_ctype 'C'");
        var owner = new NpgsqlConnectionStringBuilder(postgres.Owner) { Database = name }.ConnectionString;
        await using var connection = new NpgsqlConnection(owner);
        await connection.OpenAsync(Ct);
        await using (var install = new NpgsqlCommand(LeveeSchema.Create(), connection))
        {
            await install.ExecuteNonQueryAsync(Ct);
        }
        await using var command = new NpgsqlCommand("""
            insert into levee_idempotency (scope, holder, subject, operation, key, input_hash, expires_at)
              values ('acme', @h, 'ada', 'notes.create', 'k', '\x01', 'infinity');
            select octet_length(holder_key) || '|' || (holder_key = convert_to(holder, 'LATIN1'))::text from levee_idempotency;
            """, connection);
        command.Parameters.AddWithValue("h", new string('é', 15));

        Assert.Equal("15|true", (string?)await command.ExecuteScalarAsync(Ct));
    }

    [Fact]
    public async Task A_long_holders_key_is_kept_and_replayed_to_it_alone_and_every_holders_reach_apart_from_none()
    {
        var tenant = NewTenant();
        var one = Long();
        var sibling = one[..^1] + (one[^1] == 'A' ? 'B' : 'A');

        Assert.Equal("""{"state": "claimed"}""", await AppAsync(postgres.App, tenant, one, ClaimAndKeep, values: [("key", "k"), ("result", "one's")]));
        Assert.Equal("""{"state": "claimed"}""", await AppAsync(postgres.App, tenant, sibling, ClaimAndKeep, values: [("key", "k"), ("result", "sibling's")]));
        Assert.Equal("""{"state": "kept", "result": "one's"}""", await AppAsync(postgres.App, tenant, one, Claim, values: ("key", "k")));
        Assert.Equal("""{"state": "kept", "result": "sibling's"}""", await AppAsync(postgres.App, tenant, sibling, Claim, values: ("key", "k")));
        Assert.Equal("""{"state": "claimed"}""", await AppAsync(postgres.App, tenant, "", Claim, values: ("key", "k")));

        // Reaching every holder or none is one holder (''), its answer kept from the other reach: replayed, never run again.
        Assert.Equal("""{"state": "claimed"}""", await AppAsync(postgres.App, tenant, "", ClaimAndKeep, values: [("key", "none-first"), ("result", "none's")]));
        Assert.Equal("""{"state": "replayed"}""", await AppAsync(postgres.App, tenant, "", Claim, every: true, values: ("key", "none-first")));
        Assert.Equal("""{"state": "claimed"}""", await AppAsync(postgres.App, tenant, "", ClaimAndKeep, every: true, values: [("key", "every-first"), ("result", "every's")]));
        Assert.Equal("""{"state": "replayed"}""", await AppAsync(postgres.App, tenant, "", Claim, values: ("key", "every-first")));
        Assert.Equal("""{"state": "kept", "result": "every's"}""", await AppAsync(postgres.App, tenant, "", Claim, every: true, values: ("key", "every-first")));
    }

    [Fact]
    public async Task A_long_holders_effect_lands_once_for_it_alone_in_a_scope_or_the_platforms()
    {
        var tenant = NewTenant();
        var one = Long();
        var sibling = one[..^1] + (one[^1] == 'A' ? 'B' : 'A');
        async Task<string> FoundAsync(string scope, string holder, bool every = false, bool platform = false) =>
            (string)(await AppAsync(postgres.App, platform ? "" : scope, holder, $"select c ->> 'found' from ({OnceClaim}) x(c)", every, platform,
                ("scope", platform ? null : scope), ("key", "e-1")))!;

        Assert.Equal(true, await AppAsync(postgres.App, tenant, one, OnceLand, values: [("scope", tenant), ("key", "e-1")]));
        Assert.Equal("landed", await FoundAsync(tenant, one));
        Assert.Equal("claimed", await FoundAsync(tenant, sibling));
        Assert.Equal("claimed", await FoundAsync(tenant, ""));
        // Every holder's reach is a marker of its own, as in 0.17.0.
        Assert.Equal("claimed", await FoundAsync(tenant, "", every: true));

        Assert.Equal(true, await AppAsync(postgres.App, "", one, OnceLand, platform: true, values: [("scope", null), ("key", "e-1")]));
        Assert.Equal("landed", await FoundAsync("", one, platform: true));
        Assert.Equal("claimed", await FoundAsync("", sibling, platform: true));
        Assert.Equal(1L, await postgres.CountAsync("select count(*) from levee_once where key = 'e-1' and scope is null and holder = $1 and state = 'landed'", one));
    }

    [Theory]
    [InlineData("idempotency", true)]
    [InlineData("idempotency", false)]
    [InlineData("once", true)]
    [InlineData("once", false)]
    public async Task A_long_holders_second_claim_waits_on_the_first_and_reads_what_it_committed(string ledger, bool commits)
    {
        var (tenant, holder) = (NewTenant(), Long());
        var (claim, values) = ledger == "idempotency"
            ? (Claim, new[] { ("key", (object?)"k") })
            : ($"select c ->> 'found' from ({OnceClaim}) x(c)", new[] { ("scope", (object?)tenant), ("key", "e-1") });
        await using var first = new NpgsqlConnection(postgres.App);
        await first.OpenAsync(Ct);
        await using var firstTx = await first.BeginTransactionAsync(Ct);
        var claimed = await AsAsync(first, firstTx, tenant, holder, false, false, claim, values);
        if (ledger == "idempotency")
        {
            await AsAsync(first, firstTx, tenant, holder, false, false, "select levee_idempotency_complete('ada', 'notes.create', 'k', 'first''s', interval '1 day')");
        }

        await using var second = new NpgsqlConnection(postgres.App);
        await second.OpenAsync(Ct);
        var waiting = Task.Run(async () =>
        {
            await using var tx = await second.BeginTransactionAsync(Ct);
            var found = await AsAsync(second, tx, tenant, holder, false, false, claim, values);
            await tx.CommitAsync(Ct);
            return found;
        }, Ct);
        while (await postgres.CountAsync("select count(*) from pg_locks where pid = $1 and not granted", second.ProcessID) == 0)
        {
            if (waiting.IsCompleted)
            {
                Assert.Fail($"The second claim answered {await waiting} before the first ended.");
            }
            await Task.Delay(20, Ct);
        }
        if (commits)
        {
            await firstTx.CommitAsync(Ct);
        }
        else
        {
            await firstTx.RollbackAsync(Ct);
        }

        Assert.Equal(ledger == "idempotency" ? """{"state": "claimed"}""" : "claimed", claimed);
        Assert.Equal((ledger, commits) switch
        {
            ("idempotency", true) => """{"state": "kept", "result": "first's"}""",
            ("idempotency", false) => """{"state": "claimed"}""",
            (_, true) => "in_flight",
            _ => "claimed",
        }, await waiting);
    }

    /// <summary>
    /// A database of its own, made and granted by an owner held to row-level security as an app's is (no superuser, no bypass),
    /// so the ledgers' writers, its functions, meet their tables' policies: the owner's connection string and the app's.
    /// </summary>
    private async Task<(string Owner, string App)> OwnedAsync()
    {
        var (name, role) = ($"ledger_keys_{Guid.CreateVersion7():N}", $"owner_{Guid.CreateVersion7():N}"[..30]);
        await postgres.ExecuteAsync($"create role {role} login password 'owner' nosuperuser nobypassrls nocreaterole nocreatedb");
        await postgres.ExecuteAsync($"create database {name} owner {role}");
        var owner = new NpgsqlConnectionStringBuilder(postgres.Owner) { Database = name, Username = role, Password = "owner" }.ConnectionString;
        await PostgresFixture.ExecuteOnAsync(owner, $"{LeveeSchema.Sql}\n{LeveeSchema.Grants("app")}");
        return (owner, new NpgsqlConnectionStringBuilder(postgres.App) { Database = name }.ConnectionString);
    }

    /// <summary>
    /// Rows of other keys under the ledger keys a holder's calls compute (two keys of one SHA-256, made here by writing past the
    /// triggers): another holder's, another subject's, another reach's, and another scope's, which row-level security hides from
    /// the caller. Each claim of them is refused as a statement's error, never waiting and never reading, removing or taking the
    /// other's row; each completion of them changes nothing.
    /// </summary>
    [Fact]
    public async Task A_row_of_another_key_under_the_same_ledger_key_is_refused_and_left_as_it_was()
    {
        var (owner, app) = await OwnedAsync();
        var holder = Long();
        await using (var forge = new NpgsqlConnection(owner))
        {
            await forge.OpenAsync(Ct);
            await using var command = new NpgsqlCommand("""
                alter table levee_idempotency no force row level security, disable trigger levee_idempotency_ledger_key;
                alter table levee_once no force row level security, disable trigger levee_once_ledger_key;
                insert into levee_idempotency (scope, holder, subject, operation, key, input_hash, result, expires_at, ledger_key)
                  select scope, holder, subject, 'notes.create', key, '\x01', 'theirs', expires_at, levee_ledger_key('acme', 'ada', 'notes.create', key, @h)
                  from (values ('acme', 'other', 'ada', 'live', 'infinity'::timestamptz), ('acme', 'other', 'ada', 'gone', '2000-01-01'),
                               ('acme', @h, 'bob', 'subject', 'infinity'), ('globex', @h, 'ada', 'hidden', 'infinity')) k(scope, holder, subject, key, expires_at);
                insert into levee_once (id, scope, holder, every_holder, effect, key, state, at, ended_at, expires_at, turn, ledger_key)
                  select gen_random_uuid(), scope, holder, every, 'meter.charge', key, 'landed', now(), now(), now() + interval '30 days', 3,
                    levee_ledger_key('acme', @h, 'false', 'meter.charge', key)
                  from (values ('acme', 'other', false, 'e-holder'), ('acme', @h, true, 'e-every'), ('globex', @h, false, 'e-hidden')) m(scope, holder, every, key);
                alter table levee_idempotency force row level security, enable trigger levee_idempotency_ledger_key;
                alter table levee_once force row level security, enable trigger levee_once_ledger_key;
                """, forge);
            command.Parameters.AddWithValue("h", holder);
            await command.ExecuteNonQueryAsync(Ct);
        }

        // A row the caller reads is refused by the writer; one its scope's policy hides, by the writer or by the policy, as
        // Postgres's minor checks the one or the other first: the policy's refusal told as row-level security's by its routine,
        // whatever language the server speaks.
        string[] Refusals(string key) => key.EndsWith("hidden", StringComparison.Ordinal)
            ? [PostgresErrorCodes.RaiseException, PostgresErrorCodes.InsufficientPrivilege]
            : [PostgresErrorCodes.RaiseException];
        static void Told(PostgresException refused) => Assert.Equal(refused.SqlState == PostgresErrorCodes.InsufficientPrivilege,
            PostgresUnitOfWorkFactory<Sample.Adapters.SampleDbContext>.RowSecurityRefused(refused));
        foreach (var key in new[] { "live", "gone", "subject", "hidden" })
        {
            var refused = await Assert.ThrowsAsync<PostgresException>(() => AppAsync(app, "acme", holder, Claim, values: ("key", key)));
            Assert.Contains(refused.SqlState, Refusals(key));
            Told(refused);
        }
        await AppAsync(app, "acme", holder, "select levee_idempotency_complete('ada', 'notes.create', 'live', 'mine', interval '1 minute'), "
            + "levee_idempotency_complete('ada', 'notes.create', 'gone', 'mine'), levee_idempotency_complete('ada', 'notes.create', 'hidden', 'mine')");
        foreach (var key in new[] { "e-holder", "e-every", "e-hidden" })
        {
            var refused = await Assert.ThrowsAsync<PostgresException>(() => AppAsync(app, "acme", holder, OnceClaim, values: [("scope", "acme"), ("key", key)]));
            Assert.Contains(refused.SqlState, Refusals(key));
            Told(refused);
        }

        await using var read = new NpgsqlConnection(owner);
        await read.OpenAsync(Ct);
        await using (var platform = new NpgsqlCommand("select set_config('levee.platform', 'on', false)", read))
        {
            await platform.ExecuteNonQueryAsync(Ct);
        }
        await using var kept = new NpgsqlCommand("""
            select
              (select string_agg(key || '|' || scope || '|' || result || '|' || (expires_at = 'infinity')::text, ',' order by key) from levee_idempotency),
              (select string_agg(key || '|' || scope || '|' || state || '|' || turn, ',' order by key) from levee_once)
            """, read);
        await using var row = await kept.ExecuteReaderAsync(Ct);
        await row.ReadAsync(Ct);
        Assert.Equal(("gone|acme|theirs|false,hidden|globex|theirs|true,live|acme|theirs|true,subject|acme|theirs|true",
            "e-every|acme|landed|3,e-hidden|globex|landed|3,e-holder|acme|landed|3"), (row.GetString(0), row.GetString(1)));
    }

    /// <summary>
    /// A key longer than any index entry holds, in every part (its scope, subject, operation, key and holder, or its effect's
    /// key): claimed, kept and replayed, and its effect landed once. The parts are kept apart: no two keys meet by moving text
    /// from one part to the next, and a platform's marker (no scope) is never a scope of ''.
    /// </summary>
    [Fact]
    public async Task A_key_of_any_length_is_claimed_kept_and_replayed_and_its_effect_lands_once_each_part_apart()
    {
        var (tenant, holder, subject, operation, key) = (NewTenant() + Long(3000), Long(), Long(), Long(), Long());
        const string claim = "select levee_idempotency_claim(@subject, @operation, @key, '\\x01', true)::text";
        const string keep = "select levee_idempotency_claim(@subject, @operation, @key, '\\x01', true)::text, "
            + "levee_idempotency_complete(@subject, @operation, @key, @result, interval '1 day')";

        Assert.Equal("""{"state": "claimed"}""", await AppAsync(postgres.App, tenant, holder, keep,
            values: [("subject", subject), ("operation", operation), ("key", key), ("result", "long")]));
        Assert.Equal("""{"state": "kept", "result": "long"}""", await AppAsync(postgres.App, tenant, holder, claim,
            values: [("subject", subject), ("operation", operation), ("key", key)]));
        Assert.Equal(true, await AppAsync(postgres.App, tenant, holder, OnceLand, values: [("scope", tenant), ("key", key)]));
        Assert.Equal("landed", await AppAsync(postgres.App, tenant, holder, $"select c ->> 'found' from ({OnceClaim}) x(c)",
            values: [("scope", tenant), ("key", key)]));

        Assert.Equal("""{"state": "claimed"}""", await AppAsync(postgres.App, tenant, "", keep,
            values: [("subject", "ab"), ("operation", "notes.create"), ("key", "c"), ("result", "ab|c")]));
        Assert.Equal("""{"state": "claimed"}""", await AppAsync(postgres.App, tenant, "", claim,
            values: [("subject", "a"), ("operation", "notes.create"), ("key", "bc")]));
        Assert.Equal(1L, await postgres.CountAsync("""
            select case when levee_ledger_key(null, '', 'false', 'e', 'k') <> levee_ledger_key('', '', 'false', 'e', 'k')
              and levee_ledger_key('ab', 'c', '', '', '') <> levee_ledger_key('a', 'bc', '', '', '') then 1::int8 else 0 end
            """));
    }

    /// <summary>
    /// A session with <c>standard_conforming_strings</c> off, a database's or a role's default an old Host doesn't set: its
    /// claims answer as any session's, under the same ledger key, since no function reads a backslash in a literal.
    /// </summary>
    [Fact]
    public async Task A_session_reading_backslashes_as_escapes_claims_and_lands_under_the_same_ledger_key()
    {
        var (tenant, holder) = (NewTenant(), Long());
        await using var connection = new NpgsqlConnection(postgres.App);
        await connection.OpenAsync(Ct);
        await using var tx = await connection.BeginTransactionAsync(Ct);
        await using (var off = new NpgsqlCommand("set local standard_conforming_strings = off; set local escape_string_warning = off", connection, tx))
        {
            await off.ExecuteNonQueryAsync(Ct);
        }
        Assert.Equal("""{"state": "claimed"}""", await AsAsync(connection, tx, tenant, holder, false, false,
            "select levee_idempotency_claim('ada', 'notes.create', @key, decode('01', 'hex'), true)::text", ("key", "escaped")));
        Assert.Equal(true, await AsAsync(connection, tx, tenant, holder, false, false, OnceLand, [("scope", tenant), ("key", "escaped")]));
        await tx.CommitAsync(Ct);
        Assert.Equal(2L, await postgres.CountAsync("""
            select (select count(*) from levee_idempotency i where i.scope = $1 and i.ledger_key = levee_ledger_key(i.scope, i.subject, i.operation, i.key, i.holder))
              + (select count(*) from levee_once o where o.scope = $1 and o.ledger_key = levee_ledger_key(o.scope, o.holder, o.every_holder::text, o.effect, o.key))
            """, tenant));

        Assert.Equal("""{"state": "replayed"}""", await AppAsync(postgres.App, tenant, holder, Claim, values: ("key", "escaped")));
        Assert.Equal("landed", await AppAsync(postgres.App, tenant, holder, $"select c ->> 'found' from ({OnceClaim}) x(c)",
            values: [("scope", tenant), ("key", "escaped")]));
    }

    /// <summary>
    /// A marker swept while a claim of its key waits on it (the platform's sweep holding it, then removing it): the claim, finding
    /// it gone, makes and claims its own, and lands it by what it was answered.
    /// </summary>
    [Fact]
    public async Task A_marker_swept_while_its_claim_waits_on_it_is_claimed_afresh_and_lands()
    {
        var tenant = NewTenant();
        Assert.Equal(true, await AppAsync(postgres.App, tenant, "", OnceLand, values: [("scope", tenant), ("key", "e-1")]));
        await using var sweep = new NpgsqlConnection(postgres.Owner);
        await sweep.OpenAsync(Ct);
        await using var sweepTx = await sweep.BeginTransactionAsync(Ct);
        await using (var hold = new NpgsqlCommand($"select id from levee_once where scope = '{tenant}' and key = 'e-1' for update", sweep, sweepTx))
        {
            Assert.NotNull(await hold.ExecuteScalarAsync(Ct));
        }

        await using var claimer = new NpgsqlConnection(postgres.App);
        await claimer.OpenAsync(Ct);
        var claiming = Task.Run(async () =>
        {
            await using var tx = await claimer.BeginTransactionAsync(Ct);
            var found = (string)(await AsAsync(claimer, tx, tenant, "", false, false, $"select ({OnceClaim})::text", ("scope", tenant), ("key", "e-1")))!;
            await tx.CommitAsync(Ct);
            return found;
        }, Ct);
        while (await postgres.CountAsync("select count(*) from pg_locks where pid = $1 and not granted", claimer.ProcessID) == 0)
        {
            if (claiming.IsCompleted)
            {
                Assert.Fail($"The claim answered {await claiming} before the sweep ended.");
            }
            await Task.Delay(20, Ct);
        }
        await using (var remove = new NpgsqlCommand($"delete from levee_once where scope = '{tenant}' and key = 'e-1'", sweep, sweepTx))
        {
            await remove.ExecuteNonQueryAsync(Ct);
        }
        await sweepTx.CommitAsync(Ct);

        using var found = System.Text.Json.JsonDocument.Parse(await claiming);
        Assert.Equal("claimed", found.RootElement.GetProperty("found").GetString());
        Assert.Equal(true, await AppAsync(postgres.App, tenant, "",
            $"select levee_once_end('{found.RootElement.GetProperty("id").GetString()}', '{found.RootElement.GetProperty("claim").GetString()}', 'landed')"));
        Assert.Equal(1L, await postgres.CountAsync($"select count(*) from levee_once where scope = '{tenant}' and key = 'e-1' and state = 'landed'"));
    }

    /// <summary>Two retries of a kept key at once: the second is answered while the first's transaction is still open, never waiting on it.</summary>
    [Fact]
    public async Task A_kept_keys_retries_at_once_are_each_answered_without_waiting_on_the_other()
    {
        var tenant = NewTenant();
        await AppAsync(postgres.App, tenant, "", ClaimAndKeep, values: [("key", "k"), ("result", "kept")]);
        await using var first = new NpgsqlConnection(postgres.App);
        await first.OpenAsync(Ct);
        await using var firstTx = await first.BeginTransactionAsync(Ct);
        Assert.Equal("""{"state": "kept", "result": "kept"}""", await AsAsync(first, firstTx, tenant, "", false, false, Claim, ("key", "k")));

        await using var second = new NpgsqlConnection(postgres.App);
        await second.OpenAsync(Ct);
        await using var secondTx = await second.BeginTransactionAsync(Ct);
        await AsAsync(second, secondTx, tenant, "", false, false, "select set_config('lock_timeout', '1s', true)");
        Assert.Equal("""{"state": "kept", "result": "kept"}""", await AsAsync(second, secondTx, tenant, "", false, false, Claim, ("key", "k")));
    }

    [Fact]
    public async Task A_long_holders_keyed_send_done_once_is_sent_once_for_it_and_again_for_a_sibling()
    {
        using var wire = new PostWire();
        wire.Answers("one's").Answers("sibling's");
        wire.Reads = _ => HttpStatusCode.OK;
        using var host = OnceHost(postgres.App, postgres.JobsSource, wire);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var tenant = NewTenant();
        var holder = Long();
        var one = new TenantAgent($"agent@{tenant}", tenant, holder);
        var sibling = one with { Holder = holder[..^1] + (holder[^1] == 'A' ? 'B' : 'A') };
        var send = new PostLetterOnce(tenant, "ada", $"send-{Guid.CreateVersion7():N}");

        var first = await dispatcher.SendAsync(send, one, "letter-1", Ct);
        var again = await dispatcher.SendAsync(send, one, "letter-1", Ct);
        var rerun = await dispatcher.SendAsync(send, one, "letter-2", Ct);
        var theirs = await dispatcher.SendAsync(send, sibling, "letter-1", Ct);

        Assert.Equal(("one's", "one's", "sibling's"), (first.Value, again.Value, theirs.Value));
        Assert.Equal($"letter-of-{send.SendId}", rerun.Value);
        Assert.Equal(2, wire.Posts);
    }
}
