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

        await OwnerAsync(owner, PostgresFixture.SchemaUpgrade);
        await OwnerAsync(owner, PostgresFixture.SchemaUpgrade);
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

        await OwnerAsync(owner, PostgresFixture.SchemaUpgrade);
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

    private const string PlatformAgent = "select set_config('levee.scope', '', true), set_config('levee.platform', 'on', true), set_config('levee.holder', 'agent:1', true), set_config('levee.holders', '', true)";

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
        // Oxbow's step of the deploy, which this release's Hosts start only after.
        await OwnerAsync(owner, PostgresFixture.OxbowUpgrade);
        return owner;
    }

    private string AppOf(string owner) => new NpgsqlConnectionStringBuilder(postgres.App) { Database = new NpgsqlConnectionStringBuilder(owner).Database }.ConnectionString;

    /// <summary>
    /// What a release's writers kept, held, unheld and every holder's, upgraded twice by an owner its policies hold: each caller is
    /// answered as before (a landed effect is landed, so nothing is sent again), each ledger is keyed by its whole key's
    /// ledger_key alone, and a long holder claims. A read whose snapshot was taken before the upgrade still sees the markers there
    /// before it.
    /// </summary>
    [Theory]
    [InlineData("0.17.0")]
    [InlineData("0.17.1")]
    public async Task What_a_release_kept_is_answered_as_before_once_upgraded_twice_by_an_owner_held_to_its_policies(string release)
    {
        var owner = await InstalledByAnOwnerAsync(release);
        var app = AppOf(owner);
        await AppStepsAsync(app, Unheld, KeptAs("k", "none"));
        await AppStepsAsync(app, Agent, KeptAs("k", "agent"));
        await AppStepsAsync(app, Every, KeptAs("k-every", "every"));
        await AppStepsAsync(app, Agent, Landed("acme", "e-1"));
        await AppStepsAsync(app, Unheld, Found("acme", "e-2"));
        await AppStepsAsync(app, PlatformAgent, Landed(null, "e-3"));

        await using var before = new NpgsqlConnection(app);
        await before.OpenAsync(Ct);
        await using var snapshot = await before.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead, Ct);
        await using (var set = new NpgsqlCommand(Platform017, before, snapshot))
        {
            await set.ExecuteNonQueryAsync(Ct);
        }

        await OwnerAsync(owner, PostgresFixture.SchemaUpgrade);
        await OwnerAsync(owner, PostgresFixture.SchemaUpgrade);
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
        Assert.Equal("landed", await AppStepsAsync(app, PlatformAgent, Found(null, "e-3")));
        var holder = Convert.ToBase64String(RandomNumberGenerator.GetBytes(6000));
        Assert.Equal("""{"state": "claimed"}""", await AppStepsAsync(app, Holding(holder), Claimed("k")));
        Assert.Equal("claimed", await AppStepsAsync(app, Holding(holder), Found("acme", "e-1")));

        Assert.Equal("PRIMARY KEY (ledger_key)|UNIQUE NULLS NOT DISTINCT (ledger_key)|t|t|0|f",
            await OwnerScalarAsync(owner, """
                select concat_ws('|',
                  (select pg_get_constraintdef(oid) from pg_constraint where conrelid = 'levee_idempotency'::regclass and contype = 'p'),
                  (select pg_get_constraintdef(oid) from pg_constraint where conname = 'levee_once_effect'),
                  (select relforcerowsecurity from pg_class where oid = 'levee_idempotency'::regclass),
                  (select relforcerowsecurity from pg_class where oid = 'levee_once'::regclass),
                  (select count(*) from pg_attribute where attname in ('holder_key', 'ledger_key') and not attnotnull and attrelid in ('levee_idempotency'::regclass, 'levee_once'::regclass)),
                  (select attnotnull from pg_attribute where attrelid = 'levee_once'::regclass and attname = 'scope'))
                """));
    }

    private static string Incompressible(int length) => Convert.ToBase64String(RandomNumberGenerator.GetBytes(length))[..length];

    /// <summary>The longest part <paramref name="sql"/> of <paramref name="app"/>'s writers took, as <paramref name="settings"/> sent it, before its index entry was refused.</summary>
    private static async Task<string> LongestAsync(string app, string settings, Func<string, string> sql)
    {
        async Task<bool> FitsAsync(string part)
        {
            await using var connection = new NpgsqlConnection(app);
            await connection.OpenAsync(Ct);
            await using var tx = await connection.BeginTransactionAsync(Ct);
            await using (var set = new NpgsqlCommand(settings, connection, tx))
            {
                await set.ExecuteNonQueryAsync(Ct);
            }
            try
            {
                await using var command = new NpgsqlCommand(sql(part), connection, tx);
                await command.ExecuteNonQueryAsync(Ct);
                return true;
            }
            catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.ProgramLimitExceeded)
            {
                return false;
            }
        }
        var (fits, over, longest) = (1000, 4000, "");
        while (over - fits > 1)
        {
            var middle = (fits + over) / 2;
            var part = Incompressible(middle);
            (fits, over, longest) = await FitsAsync(part) ? (middle, over, part) : (fits, middle, longest);
        }
        Assert.InRange(longest.Length, 1001, 3999);
        return longest;
    }

    /// <summary>
    /// The longest unheld key a release kept, its index entry at the limit: the upgrade keeps it, it's replayed, and one as long,
    /// and one longer than any entry holds, is claimed after.
    /// </summary>
    [Theory]
    [InlineData("0.17.0")]
    [InlineData("0.17.1")]
    public async Task The_longest_unheld_key_a_release_kept_is_upgraded_replayed_and_claimed_again_as_long_and_longer(string release)
    {
        var owner = await InstalledByAnOwnerAsync(release);
        var app = AppOf(owner);
        var subject = await LongestAsync(app, Unheld, subject => Claimed("k", subject));
        var effect = await LongestAsync(app, Unheld, key => Found("acme", key));
        var (subjectLength, effectLength) = (subject.Length, effect.Length);
        await AppStepsAsync(app, Unheld, KeptAs("k", "kept").Replace("'ada@acme'", $"'{subject}'", StringComparison.Ordinal));
        await AppStepsAsync(app, Unheld, Landed("acme", effect));

        await OwnerAsync(owner, PostgresFixture.SchemaUpgrade);
        await OwnerAsync(owner, PostgresFixture.SchemaUpgrade);
        await OwnerAsync(owner, PostgresFixture.Modules + "\n" + PostgresFixture.Grants);

        Assert.Equal("""{"state": "kept", "result": "kept"}""", await AppStepsAsync(app, Unheld, Claimed("k", subject)));
        Assert.Equal("""{"state": "claimed"}""", await AppStepsAsync(app, Unheld, Claimed("k", Incompressible(subjectLength))));
        Assert.Equal("landed", await AppStepsAsync(app, Unheld, Found("acme", effect)));
        Assert.Equal("claimed", await AppStepsAsync(app, Unheld, Found("acme", Incompressible(effectLength))));
        Assert.Equal("""{"state": "claimed"}""", await AppStepsAsync(app, Unheld, Claimed("k", Incompressible(10_000))));
        Assert.Equal("claimed", await AppStepsAsync(app, Unheld, Found("acme", Incompressible(10_000))));
    }

    /// <summary>
    /// The key 0.17.0 kept at the limit beside a holder of 32 bytes or more that compressed below 32 in its entry, in each ledger:
    /// 0.17.1's upgrade refuses it (its holder's SHA-256 takes more room), changing nothing; this release's, run straight from
    /// 0.17.0, keeps it, twice, and it's answered as before.
    /// </summary>
    [Theory]
    [InlineData("idempotency")]
    [InlineData("once")]
    public async Task A_0_17_0_key_at_the_limit_beside_a_compressed_holder_is_upgraded_straight_past_0_17_1_and_answered_as_before(string ledger)
    {
        var owner = await InstalledByAnOwnerAsync("0.17.0");
        var app = AppOf(owner);
        var held = Holding(new string('a', 1000));
        var part = await LongestAsync(app, held, part => ledger == "idempotency" ? Claimed("k", part) : Found("acme", part));
        await AppStepsAsync(app, held, ledger == "idempotency"
            ? KeptAs("k", "kept").Replace("'ada@acme'", $"'{part}'", StringComparison.Ordinal)
            : Landed("acme", part));

        var refused = await Assert.ThrowsAsync<PostgresException>(async () => await OwnerAsync(owner,
            await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Upgrades", "0.17.1", "schema.sql"), Ct)));
        Assert.Equal(PostgresErrorCodes.ProgramLimitExceeded, refused.SqlState);
        Assert.Equal(0L, await OwnerScalarAsync(owner, "select count(*) from pg_attribute where attname = 'holder_key'"));

        await OwnerAsync(owner, PostgresFixture.SchemaUpgrade);
        await OwnerAsync(owner, PostgresFixture.SchemaUpgrade);
        await OwnerAsync(owner, PostgresFixture.Modules + "\n" + PostgresFixture.Grants);

        Assert.Equal(ledger == "idempotency" ? """{"state": "kept", "result": "kept"}""" : "landed",
            await AppStepsAsync(app, held, ledger == "idempotency" ? Claimed("k", part) : Found("acme", part)));
    }

    /// <summary>
    /// The calls a 0.17.0 or 0.17.1 Host makes of the two ledgers, as its unit of work and once markers send them (unchanged
    /// since 0.17.0): each answered as its release answered it once the owner's upgrade alone has committed, before the modules
    /// and grants run again, and after them.
    /// </summary>
    [Theory]
    [InlineData("0.17.0")]
    [InlineData("0.17.1")]
    public async Task A_releases_hosts_calls_of_the_ledgers_are_answered_as_before_once_upgraded_and_again_once_granted(string release)
    {
        var owner = await InstalledByAnOwnerAsync(release);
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
            Assert.Equal(true, await AppStepsAsync(app, PlatformAgent,
                $"select public.levee_once_settle('{id}', false)"));
            Assert.Null(await Record.ExceptionAsync(() => AppStepsAsync(app, Platform017,
                "select id as \"Id\", scope as \"Scope\", effect as \"Effect\", key as \"Key\", at as \"At\" from public.levee_once where state = 'pending' order by at, id")));
        }

        await OwnerAsync(owner, PostgresFixture.SchemaUpgrade);
        await CallsAsync("acme");
        await OwnerAsync(owner, PostgresFixture.Modules + "\n" + PostgresFixture.Grants);
        await CallsAsync("globex");

        using var db = new SampleDbContext(new DbContextOptionsBuilder<SampleDbContext>().UseNpgsql(app).Options);
        Assert.Null(await Levee.EntityFrameworkCore.OnceChecks.MissingAsync(db, [new OnceActions("post", ["letters.send"])], Ct));
    }

    /// <summary>
    /// An upgrade that fails while a ledger's policies are unforced for the owner's fill, the first ledger's or the second's once
    /// the first's key is rebuilt, leaves both keyed as they were, forced, and answered as before; run again, it completes.
    /// </summary>
    [Theory]
    [InlineData("0.17.0", "idempotency")]
    [InlineData("0.17.0", "once")]
    [InlineData("0.17.1", "idempotency")]
    [InlineData("0.17.1", "once")]
    public async Task An_upgrade_failing_inside_a_ledgers_fill_leaves_both_as_they_were_forced_and_completes_run_again(string release, string ledger)
    {
        var owner = await InstalledByAnOwnerAsync(release);
        var app = AppOf(owner);
        await AppStepsAsync(app, Unheld, KeptAs("k", "kept"));
        await AppStepsAsync(app, Unheld, Landed("acme", "e-1"));
        const string keyed = """
            select concat_ws('|',
              (select pg_get_constraintdef(oid) from pg_constraint where conrelid = 'levee_idempotency'::regclass and contype = 'p'),
              (select pg_get_constraintdef(oid) from pg_constraint where conname = 'levee_once_effect'),
              (select relforcerowsecurity from pg_class where oid = 'levee_idempotency'::regclass),
              (select relforcerowsecurity from pg_class where oid = 'levee_once'::regclass),
              (select count(*) from pg_attribute where attname = 'ledger_key' and attrelid in ('levee_idempotency'::regclass, 'levee_once'::regclass)))
            """;
        var before = await OwnerScalarAsync(owner, keyed);
        await OwnerAsync(owner, $"""
            create function fill_refused() returns trigger language plpgsql as $$ begin raise exception 'fill refused'; end $$;
            create trigger a_fill_refused before update on levee_{ledger} for each row execute function fill_refused();
            """);

        var refused = await Assert.ThrowsAsync<PostgresException>(() => OwnerAsync(owner, PostgresFixture.SchemaUpgrade));
        Assert.Equal("fill refused", refused.MessageText);
        Assert.Equal(before, await OwnerScalarAsync(owner, keyed));
        Assert.EndsWith("|t|t|0", (string)before!, StringComparison.Ordinal);
        Assert.Equal("""{"state": "kept", "result": "kept"}""", await AppStepsAsync(app, Unheld, Claimed("k")));
        Assert.Equal("landed", await AppStepsAsync(app, Unheld, Found("acme", "e-1")));

        await OwnerAsync(owner, $"drop trigger a_fill_refused on levee_{ledger}");
        await OwnerAsync(owner, PostgresFixture.SchemaUpgrade);
        await OwnerAsync(owner, PostgresFixture.Modules + "\n" + PostgresFixture.Grants);
        Assert.Equal("""{"state": "kept", "result": "kept"}""", await AppStepsAsync(app, Unheld, Claimed("k")));
        Assert.Equal("landed", await AppStepsAsync(app, Unheld, Found("acme", "e-1")));
        Assert.Equal("PRIMARY KEY (ledger_key)|UNIQUE NULLS NOT DISTINCT (ledger_key)|t|t|2", await OwnerScalarAsync(owner, keyed));
    }

    /// <summary>
    /// The upgrade's fill of a release's ledgers computes each row's keys once, by the triggers that keep them: each digest of
    /// Levee's evaluated once a row, where computing them in the fill's own update too evaluated each twice.
    /// </summary>
    [Theory]
    [InlineData("0.17.0")]
    [InlineData("0.17.1")]
    public async Task The_upgrades_fill_computes_each_ledger_rows_keys_once(string release)
    {
        var upgrades = Path.Combine(AppContext.BaseDirectory, "Upgrades", release);
        var owner = await InstalledAsync("fill_once",
            await File.ReadAllTextAsync(Path.Combine(upgrades, "schema.sql"), Ct),
            await File.ReadAllTextAsync(Path.Combine(upgrades, "grants.sql"), Ct));
        await OwnerAsync(owner, """
            insert into levee_idempotency (scope, subject, operation, key, input_hash, expires_at)
              select 'acme', 'ada', 'notes.create', 'k' || g, '\x01', 'infinity' from generate_series(1, 40) g;
            insert into levee_once (id, scope, effect, key, state, at) select gen_random_uuid(), 'acme', 'meter.charge', 'e' || g, 'landed', now() from generate_series(1, 30) g;
            """);

        await using var connection = new NpgsqlConnection(owner);
        await connection.OpenAsync(Ct);
        await using var upgrade = await connection.BeginTransactionAsync(Ct);
        await using (var counted = new NpgsqlCommand("set local track_functions = 'all';\n" + PostgresFixture.SchemaUpgrade, connection, upgrade))
        {
            await counted.ExecuteNonQueryAsync(Ct);
        }
        await using var calls = new NpgsqlCommand("""
            select pg_stat_get_xact_function_calls('levee_ledger_key(text, text, text, text, text)'::regprocedure)
              || '|' || pg_stat_get_xact_function_calls('levee_holder_key(text)'::regprocedure)
            """, connection, upgrade);
        Assert.Equal("70|70", await calls.ExecuteScalarAsync(Ct));
        await upgrade.CommitAsync(Ct);
    }

    /// <summary>A letter sent once through a release's installation is landed through it upgraded: asked again, it's read, never sent.</summary>
    [Theory]
    [InlineData("0.17.0")]
    [InlineData("0.17.1")]
    public async Task A_letter_landed_on_a_release_is_never_sent_again_once_upgraded(string release)
    {
        var owner = await InstalledByAnOwnerAsync(release);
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

        await OwnerAsync(owner, PostgresFixture.SchemaUpgrade);
        await OwnerAsync(owner, PostgresFixture.Modules + "\n" + PostgresFixture.Grants);

        using var after = HolderKeyTests.OnceHost(app, _ => NpgsqlDataSource.Create(jobs), wire);
        Assert.Equal($"letter-of-{send.SendId}", (await after.Services.GetRequiredService<Dispatcher>().SendAsync(send, agent, Ct)).Value);
        Assert.Equal(1, wire.Posts);
    }
}
