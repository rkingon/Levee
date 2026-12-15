using Levee.EntityFrameworkCore;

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
}
