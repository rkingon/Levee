using Levee.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Levee.IntegrationTests;

/// <summary>What dev reads of a kept database's drains: the roles that hold, in effect, what the drains' grants give.</summary>
public sealed class DrainStateTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_drain_role_is_one_while_it_reads_the_audit_and_moves_its_cursor()
    {
        var name = $"drains_{Guid.CreateVersion7():N}";
        await postgres.DatabaseAsync(name);
        var owner = new NpgsqlConnectionStringBuilder(postgres.Owner) { Database = name }.ConnectionString;
        var drain = $"drain_{Guid.NewGuid():N}{Guid.NewGuid():N}"[..60];
        await OwnerSetup.ExecuteAsync(owner, $"{OwnerSetup.Roles(drain)}\n{LeveeSchema.DrainGrants(drain)}", Ct);

        var granted = await OwnerSetup.StateAsync(owner, "public", Ct);
        await OwnerSetup.ExecuteAsync(owner, $"revoke update on public.levee_event_cursor from {drain}", Ct);
        var revoked = await OwnerSetup.StateAsync(owner, "public", Ct);

        await OwnerSetup.ExecuteAsync(owner, $"grant update on public.levee_event_cursor to {drain}; revoke execute on function public.levee_event_replay_settle(text, text[], text) from {drain}", Ct);
        var unsettling = await OwnerSetup.StateAsync(owner, "public", Ct);

        Assert.Contains(drain, granted.Drains!);
        Assert.DoesNotContain(drain, revoked.Drains!);
        // One that can't settle what the owner asks again isn't granted as a drain is now either.
        Assert.DoesNotContain(drain, unsettling.Drains!);
        // Still a reader of every scope's audit, so another role named as the drains' is refused while it is.
        Assert.Contains(drain, revoked.DrainReaders!);
    }

    [Fact]
    public async Task The_drains_the_owners_LeveeSchema_Drains_recorded_are_read_apart_from_one_granted_by_hand()
    {
        var name = $"declared_{Guid.CreateVersion7():N}";
        await postgres.DatabaseAsync(name);
        var owner = new NpgsqlConnectionStringBuilder(postgres.Owner) { Database = name }.ConnectionString;
        var drain = $"drain_{Guid.NewGuid():N}"[..30];
        await OwnerSetup.ExecuteAsync(owner, $"{OwnerSetup.Roles(drain)}\n{LeveeSchema.DrainGrants(drain)}", Ct);

        var byHand = await OwnerSetup.StateAsync(owner, "public", Ct);
        await OwnerSetup.ExecuteAsync(owner, LeveeSchema.Drains([drain]), Ct);
        var declared = await OwnerSetup.StateAsync(owner, "public", Ct);
        await OwnerSetup.ExecuteAsync(owner, LeveeSchema.Drains([]), Ct);
        var undeclared = await OwnerSetup.StateAsync(owner, "public", Ct);

        Assert.Contains(drain, byHand.Drains!);
        Assert.DoesNotContain(drain, byHand.DrainsDeclared ?? new HashSet<string>());
        Assert.Contains(drain, declared.DrainsDeclared!);
        Assert.DoesNotContain(drain, undeclared.DrainsDeclared!);
    }
}

/// <summary>
/// An installation from a 0.9.0 trial: its job ends recorded, but no mark that a run reached a vendor unbilled. Its grants still
/// run; a Host whose jobs declare a discard says what's missing until the owner upgrades it, and the runtime role is granted the
/// mark once grants run again.
/// </summary>
public sealed class JobReachUpgradeTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task An_installation_without_the_reach_mark_is_named_until_upgraded_and_granted()
    {
        var name = $"reach_{Guid.CreateVersion7():N}";
        var app = await postgres.DatabaseAsync(name);
        var owner = new NpgsqlConnectionStringBuilder(postgres.Owner) { Database = name }.ConnectionString;
        await OwnerSetup.ExecuteAsync(owner, $"""
            drop function public.levee_job_end_reach(regclass, bigint, timestamptz);
            create or replace function public.levee_job_end_reached_of(p_jobs regclass, p_job bigint) returns boolean language sql stable as $$ select false $$;
            drop table public.{LeveeSchema.JobReachedTable};
            """, Ct);

        await OwnerSetup.ExecuteAsync(owner, LeveeSchema.Grants("app"), Ct);
        var before = await MissingAsync(app);
        await OwnerSetup.ExecuteAsync(owner, $"{PostgresFixture.Upgraded()}\n{LeveeSchema.Grants("app")}", Ct);
        var after = await MissingAsync(app);

        Assert.Contains("public's Levee schema is from before 0.9.0, which marks a job whose run may have reached a vendor", before, StringComparison.Ordinal);
        Assert.Null(after);
    }

    /// <summary>
    /// One from before 0.11.0, whose ends keep no delivery's binding: a discard settled from the row alone would run unheld, so
    /// a Host whose jobs declare one says so until the owner upgrades it.
    /// </summary>
    [Fact]
    public async Task An_installation_whose_ends_keep_no_deliverys_binding_is_named_until_upgraded()
    {
        var name = $"bound_{Guid.CreateVersion7():N}";
        var app = await postgres.DatabaseAsync(name);
        var owner = new NpgsqlConnectionStringBuilder(postgres.Owner) { Database = name }.ConnectionString;
        await OwnerSetup.ExecuteAsync(owner, $"alter table public.{LeveeSchema.JobEndTable} drop column bound", Ct);

        var before = await MissingAsync(app);
        await OwnerSetup.ExecuteAsync(owner, $"{PostgresFixture.Upgraded()}\n{LeveeSchema.Grants("app")}", Ct);
        var after = await MissingAsync(app);

        Assert.Contains("public's Levee schema is from before 0.11.0, which keeps the binding of the vendor's delivery that enqueued a job", before, StringComparison.Ordinal);
        Assert.Null(after);
    }

    [Fact]
    public async Task The_apps_role_writes_no_mark_but_through_levees_own_function()
    {
        await using var app = new NpgsqlConnection(postgres.App);
        await app.OpenAsync(Ct);
        await using var write = new NpgsqlCommand($"insert into {LeveeSchema.JobReachedTable} (job_table, job_id) values ('public.oxbow_job'::regclass, 1)", app);

        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, (await Assert.ThrowsAsync<PostgresException>(() => write.ExecuteNonQueryAsync(Ct))).SqlState);
    }

    private static async Task<string?> MissingAsync(string app)
    {
        await using var db = new Microsoft.EntityFrameworkCore.DbContext(new Microsoft.EntityFrameworkCore.DbContextOptionsBuilder()
            .UseNpgsql(app).Options);
        return await JobEndChecksAtStart.MissingAsync(db, ["probe.send_message"], Ct);
    }

    [Fact]
    public async Task The_modules_installed_are_read_where_Levees_schema_records_them_and_none_where_it_doesnt()
    {
        var name = $"modules_{Guid.CreateVersion7():N}";
        await postgres.DatabaseAsync(name);
        var owner = new NpgsqlConnectionStringBuilder(postgres.Owner) { Database = name }.ConnectionString;
        await OwnerSetup.ExecuteAsync(owner, "insert into public.levee_module (name, version) values ('tally', 2)", Ct);

        var recorded = await OwnerSetup.StateAsync(owner, "public", Ct);
        await OwnerSetup.ExecuteAsync(owner, "drop table public.levee_module_function; drop table public.levee_module_table; drop table public.levee_module cascade;", Ct);
        var before = await OwnerSetup.StateAsync(owner, "public", Ct);

        Assert.Equal(2, recorded.Modules!["tally"]);
        Assert.Empty(before.Modules!);
    }
}
