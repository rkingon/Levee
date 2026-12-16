using System.Net;
using System.Security.Cryptography;
using Levee.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Sample.Adapters;

namespace Levee.IntegrationTests;

public sealed partial class ReleaseUpgradeTests
{
    private const string Unheld = "select set_config('levee.scope', 'acme', true), set_config('levee.platform', 'off', true), set_config('levee.holder', '', true), set_config('levee.holders', '', true)";

    private const string Agent = "select set_config('levee.scope', 'acme', true), set_config('levee.platform', 'off', true), set_config('levee.holder', 'agent:1', true), set_config('levee.holders', '', true)";

    /// <summary>
    /// An installation from before holders, with a kept answer, a landed effect and audit records: upgraded, each is kept, keyed now
    /// by no holder, so the caller holding none that made it is answered as before and one holding an agent is answered none of it.
    /// </summary>
    [Fact]
    public async Task What_an_installation_from_before_holders_kept_is_its_callers_holding_none_once_upgraded()
    {
        var upgrades = Path.Combine(AppContext.BaseDirectory, "Upgrades", "0.14.0");
        var owner = await InstalledAsync("held", await File.ReadAllTextAsync(Path.Combine(upgrades, "schema.sql"), Ct),
            await File.ReadAllTextAsync(Path.Combine(upgrades, "grants.sql"), Ct));
        await OwnerAsync(owner, """
            insert into levee_idempotency (scope, subject, operation, key, input_hash, result, expires_at)
              values ('acme', 'ada@acme', 'notes.create', 'k-1', '\x01', '{"kept":true}', now() + interval '1 day');
            insert into levee_once (id, scope, effect, key, state, connection, origin, at, ended_at, expires_at)
              values (gen_random_uuid(), 'acme', 'meter.charge', 'e-1', 'landed', 'public.meters/1', null, now(), now(), now() + interval '30 days');
            insert into levee_audit (id, at, scope, subject, operation, input) values (gen_random_uuid(), now(), 'acme', 'ada@acme', 'notes.create', '{}');
            """);

        await OwnerAsync(owner, LeveeSchema.Upgrade());
        await OwnerAsync(owner, LeveeSchema.Upgrade());
        await OwnerAsync(owner, PostgresFixture.Modules + "\n" + PostgresFixture.Grants);
        var app = new Npgsql.NpgsqlConnectionStringBuilder(postgres.App) { Database = new Npgsql.NpgsqlConnectionStringBuilder(owner).Database }.ConnectionString;

        Assert.Equal("""{"state": "kept", "result": "{\"kept\":true}"}""", await AppStepsAsync(app, Unheld,
            "select levee_idempotency_claim('ada@acme', 'notes.create', 'k-1', '\\x01', true)::text"));
        Assert.Equal("""{"state": "claimed"}""", await AppStepsAsync(app, Agent,
            "select levee_idempotency_claim('ada@acme', 'notes.create', 'k-1', '\\x01', true)::text"));
        Assert.Equal(2L, await OwnerScalarAsync(owner, "select count(*) from levee_idempotency where key = 'k-1'"));

        Assert.Equal("landed", await AppStepsAsync(app, Unheld,
            "select levee_once_claim('acme', 'meter.charge', 'e-1', null, null, interval '1 minute', null, null) ->> 'found'"));
        Assert.Equal("claimed", await AppStepsAsync(app, Agent,
            "select levee_once_claim('acme', 'meter.charge', 'e-1', null, null, interval '1 minute', null, null) ->> 'found'"));

        Assert.Equal(1L, await AppStepsAsync(app, Agent, "select count(*) from levee_audit"));
        Assert.Equal(1L, await AppStepsAsync(app, Unheld, "select count(*) from levee_once where state = 'landed'"));
    }

    /// <summary>
    /// Jobs a 0.14.0 node queued, as their rows read (a target, or an operation's end naming where it was authorized): once the
    /// grants run again, each is cancelled as holding none, so a caller holding an agent is answered none of them.
    /// </summary>
    [Fact]
    public async Task A_job_queued_before_holders_is_cancelled_by_a_caller_holding_none_alone_once_granted_again()
    {
        var upgrades = Path.Combine(AppContext.BaseDirectory, "Upgrades", "0.14.0");
        var owner = await InstalledAsync("held_jobs", await File.ReadAllTextAsync(Path.Combine(upgrades, "schema.sql"), Ct),
            await File.ReadAllTextAsync(Path.Combine(upgrades, "grants.sql"), Ct));
        await OwnerAsync(owner, """
            insert into oxbow_job (id, args, kind, max_attempts, metadata, priority, queue, scheduled_at, state) values
              (101, '{"operation": "notes.create", "subject": "ada@acme", "system": false, "scope": "acme"}', 'levee_operation', 1,
                '{"levee:target": "acme"}', 1, 'default', now() + interval '1 day', 'scheduled'),
              (102, '{"operation": "notes.create", "subject": "ada@acme", "system": false,
                      "ending": {"discard": "notes.failed", "attempts": 1, "target": "acme", "targetUnscoped": false}}', 'levee_operation', 1,
                '{}', 1, 'default', now() + interval '1 day', 'scheduled'),
              (103, '{"process": "Notes.Digest", "subject": "ada@acme", "system": false, "scope": "acme", "unscoped": false}', 'levee_process', 1,
                '{"levee:target": "acme"}', 1, 'default', now() + interval '1 day', 'scheduled');
            """);

        await OwnerAsync(owner, LeveeSchema.Upgrade());
        await OwnerAsync(owner, PostgresFixture.Modules + "\n" + PostgresFixture.Grants);
        var app = new Npgsql.NpgsqlConnectionStringBuilder(postgres.App) { Database = new Npgsql.NpgsqlConnectionStringBuilder(owner).Database }.ConnectionString;

        foreach (var job in new[] { 101, 102, 103 })
        {
            var cancel = $"select coalesce(levee_oxbow_cancel_job({job}), 'none')";
            Assert.Equal("none", await AppStepsAsync(app, Agent, cancel));
            Assert.Equal("waiting", await AppStepsAsync(app, Unheld, cancel));
        }
    }

    private const string Platform017 = "select set_config('levee.scope', '', true), set_config('levee.platform', 'on', true), set_config('levee.holder', '', true), set_config('levee.holders', '', true)";

    private const string Every = "select set_config('levee.scope', 'acme', true), set_config('levee.platform', 'off', true), set_config('levee.holder', '', true), set_config('levee.holders', 'any', true)";

    private static string Holding(string holder) =>
        $"select set_config('levee.scope', 'acme', true), set_config('levee.platform', 'off', true), set_config('levee.holder', '{holder}', true), set_config('levee.holders', '', true)";

    private static string KeptAs(string key, string result) =>
        $"select levee_idempotency_claim('ada@acme', 'notes.create', '{key}', '\\x01', true)::text, levee_idempotency_complete('ada@acme', 'notes.create', '{key}', '{result}', interval '1 day')";

    private static string Claimed(string key, string subject = "ada@acme") =>
        $"select levee_idempotency_claim('{subject}', 'notes.create', '{key}', '\\x01', true)::text";

    private static string Found(string? scope, string key) =>
        $"select levee_once_claim({(scope is null ? "null" : $"'{scope}'")}, 'meter.charge', '{key}', null, null, interval '1 minute', null, null) ->> 'found'";

    private static string Landed(string? scope, string key) =>
        $"select levee_once_end((c ->> 'id')::uuid, (c ->> 'claim')::uuid, 'landed') from (select levee_once_claim({(scope is null ? "null" : $"'{scope}'")}, 'meter.charge', '{key}', null, null, interval '1 minute', null, null)) x(c)";

    /// <summary>
    /// A release's installation made by an owner held to row-level security as an app's is (no superuser, no bypass), the owner's
    /// connection string to it: its upgrade's writes to Levee's own tables meet their forced policies.
    /// </summary>
    private async Task<string> InstalledByAnOwnerAsync(string release)
    {
        var (name, role) = ($"release_owned_{Guid.CreateVersion7():N}", $"owner_{Guid.CreateVersion7():N}"[..30]);
        await postgres.ExecuteAsync($"create role {role} login password 'owner' nosuperuser nobypassrls nocreaterole nocreatedb");
        await postgres.ExecuteAsync($"create database {name} owner {role}");
        var owner = new NpgsqlConnectionStringBuilder(postgres.Owner) { Database = name, Username = role, Password = "owner" }.ConnectionString;
        var upgrades = Path.Combine(AppContext.BaseDirectory, "Upgrades", release);
        await OwnerAsync(owner, "do $$ begin execute format('revoke temporary on database %I from public', current_database()); end $$;");
        await OwnerAsync(owner, await File.ReadAllTextAsync(Path.Combine(upgrades, "schema.sql"), Ct));
        await OwnerAsync(owner, SampleDbContext.Sql + PostgresFixture.SampleHeld);
        await OwnerAsync(owner, await File.ReadAllTextAsync(Path.Combine(upgrades, "grants.sql"), Ct));
        return owner;
    }

    private string AppOf(string owner) => new NpgsqlConnectionStringBuilder(postgres.App) { Database = new NpgsqlConnectionStringBuilder(owner).Database }.ConnectionString;

    /// <summary>
    /// What 0.17.0's writers kept, held, unheld and every holder's, upgraded twice by an owner its policies hold: each caller is
    /// answered as before (a landed effect is landed, so nothing is sent again), the keys hold the holder's key, and a long holder
    /// claims. A read whose snapshot was taken before the upgrade still sees the markers there before it.
    /// </summary>
    [Fact]
    public async Task What_0_17_0_kept_is_answered_as_before_once_upgraded_twice_by_an_owner_held_to_its_policies()
    {
        var owner = await InstalledByAnOwnerAsync("0.17.0");
        var app = AppOf(owner);
        await AppStepsAsync(app, Unheld, KeptAs("k", "none"));
        await AppStepsAsync(app, Agent, KeptAs("k", "agent"));
        await AppStepsAsync(app, Every, KeptAs("k-every", "every"));
        await AppStepsAsync(app, Agent, Landed("acme", "e-1"));
        await AppStepsAsync(app, Unheld, Found("acme", "e-2"));
        await AppStepsAsync(app, Platform017.Replace("'levee.holder', ''", "'levee.holder', 'agent:1'", StringComparison.Ordinal), Landed(null, "e-3"));

        await using var before = new NpgsqlConnection(app);
        await before.OpenAsync(Ct);
        await using var snapshot = await before.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead, Ct);
        await using (var set = new NpgsqlCommand(Platform017, before, snapshot))
        {
            await set.ExecuteNonQueryAsync(Ct);
        }

        await OwnerAsync(owner, LeveeSchema.Upgrade());
        await OwnerAsync(owner, LeveeSchema.Upgrade());
        await OwnerAsync(owner, PostgresFixture.Modules + "\n" + PostgresFixture.Grants);

        await using (var pending = new NpgsqlCommand("select count(*) from levee_once where state = 'pending'", before, snapshot))
        {
            Assert.Equal(1L, await pending.ExecuteScalarAsync(Ct));
        }
        await snapshot.CommitAsync(Ct);
        Assert.Equal("""{"state": "kept", "result": "none"}""", await AppStepsAsync(app, Unheld, Claimed("k")));
        Assert.Equal("""{"state": "kept", "result": "agent"}""", await AppStepsAsync(app, Agent, Claimed("k")));
        Assert.Equal("""{"state": "kept", "result": "every"}""", await AppStepsAsync(app, Every, Claimed("k-every")));
        Assert.Equal("""{"state": "replayed"}""", await AppStepsAsync(app, Unheld, Claimed("k-every")));
        Assert.Equal("landed", await AppStepsAsync(app, Agent, Found("acme", "e-1")));
        Assert.Equal("claimed", await AppStepsAsync(app, Unheld, Found("acme", "e-1")));
        Assert.Equal("in_flight", await AppStepsAsync(app, Unheld, Found("acme", "e-2")));
        Assert.Equal("landed", await AppStepsAsync(app, Platform017.Replace("'levee.holder', ''", "'levee.holder', 'agent:1'", StringComparison.Ordinal), Found(null, "e-3")));
        var holder = Convert.ToBase64String(RandomNumberGenerator.GetBytes(6000));
        Assert.Equal("""{"state": "claimed"}""", await AppStepsAsync(app, Holding(holder), Claimed("k")));
        Assert.Equal("claimed", await AppStepsAsync(app, Holding(holder), Found("acme", "e-1")));

        Assert.Equal("PRIMARY KEY (scope, subject, operation, key, holder_key)|UNIQUE NULLS NOT DISTINCT (scope, holder_key, every_holder, effect, key)|t|t|0",
            await OwnerScalarAsync(owner, """
                select concat_ws('|',
                  (select pg_get_constraintdef(oid) from pg_constraint where conrelid = 'levee_idempotency'::regclass and contype = 'p'),
                  (select pg_get_constraintdef(oid) from pg_constraint where conname = 'levee_once_effect'),
                  (select relforcerowsecurity from pg_class where oid = 'levee_idempotency'::regclass),
                  (select relforcerowsecurity from pg_class where oid = 'levee_once'::regclass),
                  (select count(*) from pg_attribute where attname = 'holder_key' and not attnotnull and attrelid in ('levee_idempotency'::regclass, 'levee_once'::regclass)))
                """));
    }

    /// <summary>
    /// The longest unheld key 0.17.0 kept, its index entry at the limit: the upgrade keeps it, it's replayed, and one as long is
    /// claimed after, the holder's key taking no more room than the holder did.
    /// </summary>
    [Fact]
    public async Task The_longest_unheld_key_0_17_0_kept_is_upgraded_replayed_and_claimed_again_as_long()
    {
        var owner = await InstalledByAnOwnerAsync("0.17.0");
        var app = AppOf(owner);
        static string Incompressible(int length) => Convert.ToBase64String(RandomNumberGenerator.GetBytes(length))[..length];
        async Task<bool> FitsAsync(string sql)
        {
            await using var connection = new NpgsqlConnection(app);
            await connection.OpenAsync(Ct);
            await using var tx = await connection.BeginTransactionAsync(Ct);
            await using (var set = new NpgsqlCommand(Unheld, connection, tx))
            {
                await set.ExecuteNonQueryAsync(Ct);
            }
            try
            {
                await using var command = new NpgsqlCommand(sql, connection, tx);
                await command.ExecuteNonQueryAsync(Ct);
                return true;
            }
            catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.ProgramLimitExceeded)
            {
                return false;
            }
        }
        async Task<int> LongestAsync(Func<string, string> sql)
        {
            var (fits, over) = (1000, 4000);
            while (over - fits > 1)
            {
                var middle = (fits + over) / 2;
                (fits, over) = await FitsAsync(sql(Incompressible(middle))) ? (middle, over) : (fits, middle);
            }
            return fits;
        }
        var subjectLength = await LongestAsync(subject => Claimed("k", subject));
        var effectLength = await LongestAsync(key => Found("acme", key));
        var (subject, effect) = (Incompressible(subjectLength), Incompressible(effectLength));
        await AppStepsAsync(app, Unheld, KeptAs("k", "kept").Replace("'ada@acme'", $"'{subject}'", StringComparison.Ordinal));
        await AppStepsAsync(app, Unheld, Landed("acme", effect));

        await OwnerAsync(owner, LeveeSchema.Upgrade());
        await OwnerAsync(owner, LeveeSchema.Upgrade());
        await OwnerAsync(owner, PostgresFixture.Modules + "\n" + PostgresFixture.Grants);

        Assert.Equal("""{"state": "kept", "result": "kept"}""", await AppStepsAsync(app, Unheld, Claimed("k", subject)));
        Assert.Equal("""{"state": "claimed"}""", await AppStepsAsync(app, Unheld, Claimed("k", Incompressible(subjectLength))));
        Assert.Equal("landed", await AppStepsAsync(app, Unheld, Found("acme", effect)));
        Assert.Equal("claimed", await AppStepsAsync(app, Unheld, Found("acme", Incompressible(effectLength))));
    }

    /// <summary>
    /// The calls a 0.17.0 Host makes of the two ledgers, as its unit of work and once markers send them (unchanged since): each
    /// answered as 0.17.0 answered it once the owner's upgrade alone has committed, before the modules and grants run again, and
    /// after them.
    /// </summary>
    [Fact]
    public async Task A_0_17_0_hosts_calls_of_the_ledgers_are_answered_as_before_once_upgraded_and_again_once_granted()
    {
        var owner = await InstalledByAnOwnerAsync("0.17.0");
        var app = AppOf(owner);
        async Task CallsAsync(string scope)
        {
            var held = Holding("agent:1").Replace("'acme'", $"'{scope}'", StringComparison.Ordinal);
            Assert.Equal(true, await AppStepsAsync(app, held,
                "select exists (select 1 from pg_catalog.pg_attribute where attrelid = pg_catalog.to_regclass('public.levee_idempotency') and attname = 'every_holder' and not attisdropped) as \"Value\""));
            Assert.Equal(true, await AppStepsAsync(app, held,
                "select to_regprocedure('public.levee_idempotency_complete(text, text, text, text)') is not null as \"Value\""));
            Assert.Equal("""{"state": "claimed"}""", await AppStepsAsync(app, held, Claimed("k")));
            await AppStepsAsync(app, held, "select public.levee_idempotency_claim('ada@acme', 'notes.create', 'k2', '\\x01', true)::text, "
                + "public.levee_idempotency_complete('ada@acme', 'notes.create', 'k2', 'step''s')");
            Assert.Equal("""{"state": "kept", "result": "step's"}""", await AppStepsAsync(app, held, Claimed("k2")));
            Assert.Equal("""{"state": "mismatch"}""", await AppStepsAsync(app, held, Claimed("k2").Replace("'\\x01'", "'\\x02'", StringComparison.Ordinal)));
            await AppStepsAsync(app, held, "select public.levee_idempotency_sweep_processes('public.oxbow_job'::regclass)");

            Assert.Equal(true, await AppStepsAsync(app, held, Landed(scope, "e-1")));
            Assert.Equal("landed", await AppStepsAsync(app, held, Found(scope, "e-1")));
            // Handed over and its lease gone: found to reconcile, reclaimed as found, then settled by the platform.
            var reconcile = (string)(await AppStepsAsync(app, held, $"""
                select (c ->> 'id') || '|' || public.levee_once_hand((c ->> 'id')::uuid, (c ->> 'claim')::uuid, interval '0', interval '0')::text
                from (select public.levee_once_claim('{scope}', 'meter.charge', 'e-2', null, null, interval '200 milliseconds', null, null)) x(c)
                """))!;
            await Task.Delay(TimeSpan.FromMilliseconds(400), Ct);
            Assert.EndsWith("|true", reconcile, StringComparison.Ordinal);
            var id = reconcile.Split('|')[0];
            var found = (string)(await AppStepsAsync(app, held, $"select public.levee_once_claim('{scope}', 'meter.charge', 'e-2', null, null, interval '1 minute', null, null)::text"))!;
            Assert.Contains("\"found\": \"reconcile\"", found, StringComparison.Ordinal);
            var turn = System.Text.Json.JsonDocument.Parse(found).RootElement.GetProperty("turn").GetInt64();
            Assert.NotNull(await AppStepsAsync(app, held, $"select public.levee_once_reclaim('{id}', {turn}, interval '0', null, null)"));
            Assert.Equal(true, await AppStepsAsync(app, Platform017.Replace("'levee.holder', ''", "'levee.holder', 'agent:1'", StringComparison.Ordinal),
                $"select public.levee_once_settle('{id}', false)"));
            Assert.Equal(true, await AppStepsAsync(app, held, $"select public.levee_once_end('{id}', null, 'landed') or true"));
            Assert.NotNull(await AppStepsAsync(app, Platform017,
                "select count(*) from public.levee_once where state = 'pending'"));
        }

        await OwnerAsync(owner, LeveeSchema.Upgrade());
        await CallsAsync("acme");
        await OwnerAsync(owner, PostgresFixture.Modules + "\n" + PostgresFixture.Grants);
        await CallsAsync("globex");

        using var db = new SampleDbContext(new DbContextOptionsBuilder<SampleDbContext>().UseNpgsql(app).Options);
        Assert.Null(await Levee.EntityFrameworkCore.OnceChecks.MissingAsync(db, [new OnceActions("post", ["letters.send"])], Ct));
    }

    /// <summary>
    /// An upgrade that fails while the ledgers' policies are unforced for the owner's fill leaves them forced and the keys as they
    /// were; run again, it completes.
    /// </summary>
    [Fact]
    public async Task An_upgrade_failing_inside_the_ledgers_fill_leaves_their_policies_forced_and_completes_run_again()
    {
        var owner = await InstalledByAnOwnerAsync("0.17.0");
        var app = AppOf(owner);
        await AppStepsAsync(app, Unheld, KeptAs("k", "kept"));
        await OwnerAsync(owner, """
            create function fill_refused() returns trigger language plpgsql as $$ begin raise exception 'fill refused'; end $$;
            create trigger a_fill_refused before update on levee_idempotency for each row execute function fill_refused();
            """);

        var refused = await Assert.ThrowsAsync<PostgresException>(() => OwnerAsync(owner, LeveeSchema.Upgrade()));
        Assert.Equal("fill refused", refused.MessageText);
        Assert.Equal("true|0", await OwnerScalarAsync(owner, """
            select (select relforcerowsecurity from pg_class where oid = 'levee_idempotency'::regclass)::text || '|'
              || (select count(*) from pg_attribute where attrelid = 'levee_idempotency'::regclass and attname = 'holder_key')
            """));
        Assert.Equal("""{"state": "kept", "result": "kept"}""", await AppStepsAsync(app, Unheld, Claimed("k")));

        await OwnerAsync(owner, "drop trigger a_fill_refused on levee_idempotency");
        await OwnerAsync(owner, LeveeSchema.Upgrade());
        await OwnerAsync(owner, PostgresFixture.Modules + "\n" + PostgresFixture.Grants);
        Assert.Equal("""{"state": "kept", "result": "kept"}""", await AppStepsAsync(app, Unheld, Claimed("k")));
        Assert.Equal(true, await OwnerScalarAsync(owner, "select relforcerowsecurity from pg_class where oid = 'levee_idempotency'::regclass"));
    }

    /// <summary>A letter sent once through a 0.17.0 installation is landed through it upgraded: asked again, it's read, never sent.</summary>
    [Fact]
    public async Task A_letter_landed_on_0_17_0_is_never_sent_again_once_upgraded()
    {
        var owner = await InstalledByAnOwnerAsync("0.17.0");
        var app = AppOf(owner);
        var jobs = new NpgsqlConnectionStringBuilder(postgres.Jobs) { Database = new NpgsqlConnectionStringBuilder(owner).Database }.ConnectionString;
        using var wire = new PostWire();
        wire.Answers("letter-1");
        wire.Reads = _ => HttpStatusCode.OK;
        var agent = new TenantAgent("agent@acme", "acme", "agent:1");
        var send = new PostLetterOnce("acme", "ada", $"send-{Guid.CreateVersion7():N}");
        using (var before = HolderKeyTests.OnceHost(app, _ => NpgsqlDataSource.Create(jobs), wire))
        {
            Assert.Equal("letter-1", (await before.Services.GetRequiredService<Dispatcher>().SendAsync(send, agent, Ct)).Value);
        }

        await OwnerAsync(owner, LeveeSchema.Upgrade());
        await OwnerAsync(owner, PostgresFixture.Modules + "\n" + PostgresFixture.Grants);

        using var after = HolderKeyTests.OnceHost(app, _ => NpgsqlDataSource.Create(jobs), wire);
        Assert.Equal($"letter-of-{send.SendId}", (await after.Services.GetRequiredService<Dispatcher>().SendAsync(send, agent, Ct)).Value);
        Assert.Equal(1, wire.Posts);
    }
}
