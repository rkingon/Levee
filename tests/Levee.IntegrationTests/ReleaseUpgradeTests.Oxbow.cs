using Levee.EntityFrameworkCore;
using Levee.Inbound;
using Levee.Oxbow;
using Npgsql;

namespace Levee.IntegrationTests;

public sealed partial class ReleaseUpgradeTests
{
    /// <summary>
    /// 0.27 calls Oxbow's version 4 functions, which releases before it never installed: a deploy that leaves Oxbow's queue at
    /// version 3 is refused by its modules and by its grants, each naming the fix, with nothing of it kept, and a Host's start
    /// refuses it too; once Oxbow's step runs, the same deploy goes through and the Host starts.
    /// </summary>
    [Theory]
    [InlineData("0.25.0")]
    [InlineData("0.26.0")]
    public async Task A_deploy_leaving_oxbows_queue_at_version_3_is_refused_by_its_modules_its_grants_and_the_start_and_changes_nothing(string release)
    {
        var owner = await InstalledReleaseAsync(release);
        var refusal = JobsRoleChecks.OxbowBehind.Format("oxbow_", 3);
        var kept = await CatalogAsync(owner);

        var modules = await Assert.ThrowsAsync<PostgresException>(() => OwnerAsync(owner, PostgresFixture.Modules));
        var grants = await Assert.ThrowsAsync<PostgresException>(() => OwnerAsync(owner, PostgresFixture.Grants));
        var tool = await Assert.ThrowsAsync<PostgresException>(() => OwnerAsync(owner, PostgresFixture.Modules + "\n" + PostgresFixture.Grants));

        // As the start says it: the refusal, then its fix.
        Assert.All(new[] { modules, grants, tool }, refused => Assert.Equal(refusal, $"{refused.MessageText} {refused.Hint}"));
        Assert.Equal(kept.Order(StringComparer.Ordinal), (await CatalogAsync(owner)).Order(StringComparer.Ordinal));
        Assert.Contains(refusal, await StartProblemsAsync(AppOf(owner)));

        await OwnerAsync(owner, OxbowSql.Create("public"));
        await OwnerAsync(owner, PostgresFixture.Modules + "\n" + PostgresFixture.Grants);

        Assert.Equal(OxbowSql.Version.ToString(System.Globalization.CultureInfo.InvariantCulture), (await OwnerScalarAsync(owner, "select max(version)::text from oxbow_migration"))?.ToString());
        Assert.Empty(await StartProblemsAsync(AppOf(owner)));
    }

    /// <summary>
    /// A rolling deploy from 0.26.0, its webhook's accept called as its Hosts call it, as the app's role, at every step: as
    /// installed; after modules refused for want of Oxbow's version 4; once Oxbow's step installed it under 0.26.0's own
    /// functions; and once this release's modules and grants replaced them, when its job's insert wakes the queue as it commits.
    /// Staff's retry and a write's cancel of an operation's job, as the app's role, run through Oxbow's functions then.
    /// </summary>
    [Fact]
    public async Task A_0_26_0_webhook_is_kept_with_its_job_through_every_step_of_the_deploy_and_woken_once_its_modules_are_this_releases()
    {
        var owner = await InstalledReleaseAsync("0.26.0");
        var app = AppOf(owner);

        await AcceptedAsync(owner, app, "evt_installed", woken: false);
        await Assert.ThrowsAsync<PostgresException>(() => OwnerAsync(owner, PostgresFixture.Modules));
        await AcceptedAsync(owner, app, "evt_refused", woken: false);
        await OwnerAsync(owner, PostgresFixture.SchemaUpgrade + "\n" + OxbowSql.Create("public"));
        await AcceptedAsync(owner, app, "evt_oxbow", woken: false);
        await OwnerAsync(owner, PostgresFixture.Modules + "\n" + PostgresFixture.Grants);
        await AcceptedAsync(owner, app, "evt_deployed", woken: true);

        var job = (long)(await OwnerScalarAsync(owner, $"""
            insert into oxbow_job (kind, args, queue, max_attempts, state, attempt, attempted_at, finalized_at, metadata)
              values ('levee_operation', '{"{}"}', 'default', 1, 'discarded', 1, '2026-12-01T10:00:00Z', now(), '{"{"}"{OxbowSql.Target}": null{"}"}')
              returning id
            """))!;
        Assert.Equal("retried", await AdminAsync(app, $"select public.levee_oxbow_admin_retry({job}, '2026-12-01T10:00:00Z')"));
        Assert.Equal("available", await OwnerScalarAsync(owner, $"select state::text from oxbow_job where id = {job}"));
        Assert.Equal("waiting", await AdminAsync(app, $"select public.levee_oxbow_cancel_job({job})"));
        Assert.Equal("cancelled", await OwnerScalarAsync(owner, $"select state::text from oxbow_job where id = {job}"));
    }

    /// <summary>
    /// A function of Levee's calling Oxbow's keeps the owner it was made with as it's replaced: where that role can't execute
    /// Oxbow's functions, the grants are refused, whoever runs them, and a Host's start too, each naming every function and the
    /// role, until they're granted.
    /// </summary>
    [Theory]
    [InlineData("public.levee_oxbow_cancel_job(bigint)")]
    [InlineData("public.levee_oxbow_admin_retry(bigint, timestamp with time zone)")]
    public async Task Oxbows_functions_a_caller_of_levees_owner_cant_execute_are_refused_by_the_grants_and_the_start_until_granted(string caller)
    {
        var owner = await InstalledAsync("oxbow_owned", LeveeSchema.Create("public") + "\n" + OxbowSql.Create("public"), PostgresFixture.Modules + "\n" + PostgresFixture.Grants);
        var other = $"owner_{Guid.CreateVersion7():N}"[..30];
        await OwnerAsync(owner, $"create role {other} nologin; alter function {caller} owner to {other};");
        var unreachable = JobsRoleChecks.OxbowUnreachable.Format("oxbow_", 4,
            string.Join(", ", OxbowSql.Functions("oxbow_").Order(StringComparer.Ordinal).Select(f => $"{f} ({other})")));

        var refused = await Assert.ThrowsAsync<PostgresException>(() => OwnerAsync(owner, PostgresFixture.Grants));
        Assert.Contains(unreachable, await StartProblemsAsync(AppOf(owner)));
        await OwnerAsync(owner, $"grant execute on function {string.Join(", ", OxbowSql.Functions("oxbow_"))} to {other};");
        await OwnerAsync(owner, PostgresFixture.Grants);

        Assert.Equal(unreachable, refused.MessageText);
        Assert.Empty(await StartProblemsAsync(AppOf(owner)));
    }

    /// <summary>
    /// A function of the same name elsewhere, owned by a role that can't call Oxbow's, is no caller of this queue's: the grants and
    /// the start pass. Oxbow's migration table gone with its queue still there is refused by both, and by Levee's install of
    /// Oxbow's tables, naming what to restore.
    /// </summary>
    [Fact]
    public async Task Only_this_queues_callers_are_held_and_a_queue_whose_versions_are_lost_is_refused_naming_them()
    {
        var owner = await InstalledAsync("oxbow_named", LeveeSchema.Create("public") + "\n" + OxbowSql.Create("public"), PostgresFixture.Modules + "\n" + PostgresFixture.Grants);
        var other = $"owner_{Guid.CreateVersion7():N}"[..30];
        await OwnerAsync(owner, $"""
            create role {other} nologin;
            create schema elsewhere;
            create function elsewhere.levee_oxbow_cancel_job(job bigint) returns text language sql as $$ select null::text $$;
            create function public.levee_oxbow_cancel_job(job bigint, reason text) returns text language sql as $$ select null::text $$;
            alter function elsewhere.levee_oxbow_cancel_job(bigint) owner to {other};
            alter function public.levee_oxbow_cancel_job(bigint, text) owner to {other};
            """);

        await OwnerAsync(owner, PostgresFixture.Grants);
        Assert.Empty(await StartProblemsAsync(AppOf(owner)));

        await OwnerAsync(owner, "drop table oxbow_migration");
        var refused = await Assert.ThrowsAsync<PostgresException>(() => OwnerAsync(owner, PostgresFixture.Grants));
        var unrecorded = JobsRoleChecks.OxbowUnrecorded.Format("oxbow_");
        var created = await Assert.ThrowsAsync<PostgresException>(() => OwnerAsync(owner, OxbowSql.Create("public")));
        Assert.Equal((unrecorded, unrecorded), (refused.MessageText, created.MessageText));
        Assert.Contains(unrecorded, await StartProblemsAsync(AppOf(owner)));
    }

    /// <summary>A release's installation as its own CLI printed it, with its modules where the snapshot keeps them.</summary>
    private async Task<string> InstalledReleaseAsync(string release)
    {
        var upgrades = Path.Combine(AppContext.BaseDirectory, "Upgrades", release);
        var modules = Path.Combine(upgrades, "modules.sql");
        return await InstalledAsync($"oxbow_{release.Replace('.', '_')}", await File.ReadAllTextAsync(Path.Combine(upgrades, "schema.sql"), Ct),
            (File.Exists(modules) ? await File.ReadAllTextAsync(modules, Ct) + "\n" : "") + await File.ReadAllTextAsync(Path.Combine(upgrades, "grants.sql"), Ct));
    }

    /// <summary>
    /// A webhook's delivery accepted as a 0.26.0 Host calls it, as the app's role: kept with its job, which wakes the queue as it
    /// commits where <paramref name="woken"/> says it does.
    /// </summary>
    private static async Task AcceptedAsync(string owner, string app, string eventKey, bool woken)
    {
        await using var listening = new NpgsqlConnection(owner);
        await listening.OpenAsync(Ct);
        var heard = 0;
        listening.Notification += (_, n) => heard += n.Payload.Contains("\"default\"", StringComparison.Ordinal) ? 1 : 0;
        await using (var listen = new NpgsqlCommand("listen \"public.oxbow_insert\"", listening))
        {
            await listen.ExecuteNonQueryAsync(Ct);
        }
        await using (var connection = new NpgsqlConnection(app))
        {
            await connection.OpenAsync(Ct);
            await using var transaction = await connection.BeginTransactionAsync(Ct);
            await using (var own = new NpgsqlCommand(
                $"select set_config('levee.inbound', '{InboundSchema.OwnInbound}', true), set_config('levee.platform', 'on', true)", connection, transaction))
            {
                await own.ExecuteNonQueryAsync(Ct);
            }
            await using var accept = new NpgsqlCommand("""
                select public.levee_inbound_accept('public.oxbow_job'::regclass, gen_random_uuid(), 'notes', 'n1', 'vendor', $1, 'n1', 'n1@acme', 'acme',
                  null, null, 'sealed', 'default', 5, null)::text
                """, connection, transaction);
            accept.Parameters.AddWithValue(eventKey);
            await accept.ExecuteNonQueryAsync(Ct);
            await transaction.CommitAsync(Ct);
        }
        await listening.WaitAsync(TimeSpan.FromSeconds(1), Ct);

        Assert.Equal("levee_inbound", (await OwnerScalarAsync(owner,
            $"select j.kind from levee_inbound i join oxbow_job j on j.id = i.job_id where i.event_key = '{eventKey}'"))?.ToString());
        Assert.Equal(woken, heard > 0);
    }

    /// <summary>A statement as the app's role, its transaction marked as Levee's staff operations' port marks it, committed.</summary>
    private static async Task<string?> AdminAsync(string app, string sql)
    {
        await using var connection = new NpgsqlConnection(app);
        await connection.OpenAsync(Ct);
        await using var transaction = await connection.BeginTransactionAsync(Ct);
        await using (var mark = new NpgsqlCommand($"select set_config('{OxbowSql.AdminSetting}', '{OxbowSql.AdminMark}', true), set_config('levee.platform', 'on', true)",
            connection, transaction))
        {
            await mark.ExecuteNonQueryAsync(Ct);
        }
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        var answer = (await command.ExecuteScalarAsync(Ct))?.ToString();
        await transaction.CommitAsync(Ct);
        return answer;
    }
}
