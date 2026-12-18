using Levee.EntityFrameworkCore;
using Npgsql;

namespace Levee.IntegrationTests;

/// <summary>
/// The drains' roles the owner grants from what the app declares (<c>LeveeSchema.Drains</c>): each granted as a drain's, one no
/// longer declared stripped of what that granted alone, a database an earlier release granted read for its drains, and a run
/// that fails leaving every role as it was.
/// </summary>
public sealed class DrainsTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<string> OwnerAsync()
    {
        var name = $"drains_{Guid.CreateVersion7():N}";
        await postgres.DatabaseAsync(name);
        return new NpgsqlConnectionStringBuilder(postgres.Owner) { Database = name }.ConnectionString;
    }

    private static string Role(string what) => $"{what}_{Guid.NewGuid():N}";

    /// <summary>Whether <paramref name="role"/> reads every scope's audit as a drain does: select on it, and its own policy there.</summary>
    private static async Task<bool> ReadsAuditAsync(string owner, string role)
    {
        await using var connection = new NpgsqlConnection(owner);
        await connection.OpenAsync(Ct);
        await using var read = new NpgsqlCommand($"""
            select has_table_privilege('{role}', 'public.levee_audit', 'select')
              or exists (select from pg_policy p where p.polrelid = 'public.levee_audit'::regclass and p.polname = 'levee_drain_{role}')
            """, connection);
        return (bool)(await read.ExecuteScalarAsync(Ct))!;
    }

    private static async Task<string[]> RecordedAsync(string owner)
    {
        await using var connection = new NpgsqlConnection(owner);
        await connection.OpenAsync(Ct);
        await using var read = new NpgsqlCommand("select coalesce(array_agg(g.rolname::text order by g.rolname), '{}') from public.levee_drain_role d join pg_roles g on g.oid = d.role", connection);
        return (string[])(await read.ExecuteScalarAsync(Ct))!;
    }

    [Fact]
    public async Task No_drain_declared_grants_none()
    {
        var owner = await OwnerAsync();
        var idle = Role("idle");
        await OwnerSetup.ExecuteAsync(owner, $"{OwnerSetup.Roles(idle)}\n{LeveeSchema.Drains([])}", Ct);

        Assert.False(await ReadsAuditAsync(owner, idle));
        Assert.Empty(await RecordedAsync(owner));
    }

    [Fact]
    public async Task A_declared_drain_is_granted_and_one_no_longer_declared_loses_it_and_nothing_else()
    {
        var owner = await OwnerAsync();
        var (first, second) = (Role("first"), Role("second"));
        await OwnerSetup.ExecuteAsync(owner, $"{OwnerSetup.Roles(first, second)}\n{LeveeSchema.Drains([first])}", Ct);
        var granted = await ReadsAuditAsync(owner, first);
        // What the owner gave it apart from the drain's grants after they ran: not the drains' to take back.
        await OwnerSetup.ExecuteAsync(owner, $"create table public.kept_apart (id int); grant select on public.kept_apart to {first}", Ct);

        // Rotated: the drain's login is another role now.
        await OwnerSetup.ExecuteAsync(owner, LeveeSchema.Drains([second]), Ct);

        Assert.True(granted);
        Assert.False(await ReadsAuditAsync(owner, first));
        Assert.True(await ReadsAuditAsync(owner, second));
        Assert.Equal([second], await RecordedAsync(owner));
        await using var connection = new NpgsqlConnection(owner);
        await connection.OpenAsync(Ct);
        await using var kept = new NpgsqlCommand($"select has_table_privilege('{first}', 'public.kept_apart', 'select')", connection);
        Assert.True((bool)(await kept.ExecuteScalarAsync(Ct))!);

        // Every drain taken out of the app: the last role loses it too.
        await OwnerSetup.ExecuteAsync(owner, LeveeSchema.Drains([]), Ct);
        Assert.False(await ReadsAuditAsync(owner, second));
    }

    [Fact]
    public async Task A_drain_an_earlier_release_granted_is_found_by_its_policies_and_revoked_once_undeclared()
    {
        var owner = await OwnerAsync();
        var legacy = Role("legacy");
        // As 0.17.2's Tool granted it: no record kept.
        await OwnerSetup.ExecuteAsync(owner, $"{OwnerSetup.Roles(legacy)}\n{LeveeSchema.DrainGrants(legacy)}", Ct);

        await OwnerSetup.ExecuteAsync(owner, LeveeSchema.Drains([]), Ct);

        Assert.False(await ReadsAuditAsync(owner, legacy));
    }

    [Fact]
    public async Task A_drain_role_renamed_is_still_the_one_granted_and_loses_it_once_undeclared()
    {
        var owner = await OwnerAsync();
        var (granted, renamed) = (Role("granted"), Role("renamed"));
        await OwnerSetup.ExecuteAsync(owner, $"{OwnerSetup.Roles(granted)}\n{LeveeSchema.Drains([granted])}", Ct);
        await OwnerSetup.ExecuteAsync(owner, $"alter role {granted} rename to {renamed}", Ct);

        await OwnerSetup.ExecuteAsync(owner, LeveeSchema.Drains([]), Ct);

        Assert.False(await ReadsAuditAsync(owner, renamed));
    }

    [Fact]
    public async Task A_drain_the_owner_grants_by_hand_after_the_first_run_stays()
    {
        var owner = await OwnerAsync();
        var (declared, manual) = (Role("declared"), Role("manual"));
        await OwnerSetup.ExecuteAsync(owner, $"{OwnerSetup.Roles(declared, manual)}\n{LeveeSchema.Drains([declared])}", Ct);
        // A drain on a data source of its own, which no login declares: its owner grants it by hand.
        await OwnerSetup.ExecuteAsync(owner, LeveeSchema.DrainGrants(manual), Ct);

        await OwnerSetup.ExecuteAsync(owner, LeveeSchema.Drains([declared]), Ct);

        Assert.True(await ReadsAuditAsync(owner, manual));
        Assert.True(await ReadsAuditAsync(owner, declared));
    }

    [Fact]
    public async Task A_run_that_fails_leaves_every_drain_as_it_was()
    {
        var owner = await OwnerAsync();
        var kept = Role("kept");
        await OwnerSetup.ExecuteAsync(owner, $"{OwnerSetup.Roles(kept)}\n{LeveeSchema.Drains([kept])}", Ct);

        await using (var connection = new NpgsqlConnection(owner))
        {
            await connection.OpenAsync(Ct);
            await using var grants = await connection.BeginTransactionAsync(Ct);
            // A role that doesn't exist: its grant fails, after the reconciliation dropped what the kept drain held.
            await using var run = new NpgsqlCommand(LeveeSchema.Drains([Role("missing")]), connection, grants);
            await Assert.ThrowsAsync<PostgresException>(() => run.ExecuteNonQueryAsync(Ct));
        }

        Assert.True(await ReadsAuditAsync(owner, kept));
        Assert.Equal([kept], await RecordedAsync(owner));
    }
}
