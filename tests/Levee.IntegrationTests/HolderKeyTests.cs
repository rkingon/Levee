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
/// The idempotency keys and once markers keyed by their holder's <c>holder_key</c>, as the app's role sends their writers: a
/// holder of any length claims, keeps and replays as a short one does, each holder's apart, and a row another holder's under
/// the same key is neither claimed nor read.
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
    /// Two long holders of one SHA-256, made here by writing a row past the trigger: each claim of the other's key is refused, as
    /// a statement's error, never looping and never reading the other's row; each completion of it changes nothing.
    /// </summary>
    [Fact]
    public async Task A_key_another_holder_holds_under_the_same_holder_key_is_refused_and_left_as_it_was()
    {
        var app = await postgres.DatabaseAsync($"holder_keys_{Guid.CreateVersion7():N}");
        var owner = new NpgsqlConnectionStringBuilder(postgres.Owner) { Database = new NpgsqlConnectionStringBuilder(app).Database }.ConnectionString;
        var holder = Long();
        await using (var forge = new NpgsqlConnection(owner))
        {
            await forge.OpenAsync(Ct);
            await using var command = new NpgsqlCommand("""
                alter table levee_idempotency disable trigger levee_idempotency_holder_key;
                alter table levee_once disable trigger levee_once_holder_key;
                insert into levee_idempotency (scope, holder, holder_key, subject, operation, key, input_hash, result, expires_at) values
                  ('acme', 'other', levee_holder_key(@h), 'ada', 'notes.create', 'live', '\x01', 'theirs', 'infinity'),
                  ('acme', 'other', levee_holder_key(@h), 'ada', 'notes.create', 'gone', '\x01', 'theirs', '2000-01-01');
                insert into levee_once (id, scope, holder, holder_key, every_holder, effect, key, state, at, ended_at, expires_at, turn)
                  values (gen_random_uuid(), 'acme', 'other', levee_holder_key(@h), false, 'meter.charge', 'e-1', 'landed', now(), now(), now() + interval '30 days', 3);
                alter table levee_idempotency enable trigger levee_idempotency_holder_key;
                alter table levee_once enable trigger levee_once_holder_key;
                """, forge);
            command.Parameters.AddWithValue("h", holder);
            await command.ExecuteNonQueryAsync(Ct);
        }

        foreach (var key in new[] { "live", "gone" })
        {
            var refused = await Assert.ThrowsAsync<PostgresException>(() => AppAsync(app, "acme", holder, Claim, values: ("key", key)));
            Assert.Equal(PostgresErrorCodes.RaiseException, refused.SqlState);
        }
        await AppAsync(app, "acme", holder, "select levee_idempotency_complete('ada', 'notes.create', 'live', 'mine', interval '1 minute'), "
            + "levee_idempotency_complete('ada', 'notes.create', 'gone', 'mine')");
        var marker = await Assert.ThrowsAsync<PostgresException>(() => AppAsync(app, "acme", holder, OnceClaim, values: [("scope", "acme"), ("key", "e-1")]));
        Assert.Equal(PostgresErrorCodes.RaiseException, marker.SqlState);

        await using var read = new NpgsqlConnection(owner);
        await read.OpenAsync(Ct);
        await using var kept = new NpgsqlCommand("""
            select (select string_agg(key || '|' || result || '|' || (expires_at = 'infinity')::text, ',' order by key) from levee_idempotency),
              (select string_agg(holder || '|' || state || '|' || turn, ',') from levee_once)
            """, read);
        await using var row = await kept.ExecuteReaderAsync(Ct);
        await row.ReadAsync(Ct);
        Assert.Equal(("gone|theirs|false,live|theirs|true", "other|landed|3"), (row.GetString(0), row.GetString(1)));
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
