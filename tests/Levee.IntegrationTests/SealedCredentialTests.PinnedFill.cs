using Levee.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;
using Oxbow;

namespace Levee.IntegrationTests;

/// <summary>
/// A read held to a member or a parent, sent under a read kept for everyone, sending the platform's shared credential: it reads
/// in one snapshot taken before it locks the credential's table, so the policy it proves is the table's only where a unit it was
/// sent under, on the same database, held the table since before that snapshot.
/// </summary>
public sealed partial class SealedCredentialTests
{
    private sealed record FillDatabase(string App, string Owner);

    /// <summary>A database of its own: the meter's tables, a partition under <see cref="PinnedFill.Organization"/>, and its member.</summary>
    private async Task<FillDatabase> FillDatabaseAsync(string tenant)
    {
        var name = $"pinned_fill_{Guid.CreateVersion7():N}";
        var app = await postgres.DatabaseAsync(name);
        var owner = new NpgsqlConnectionStringBuilder(postgres.Owner) { Database = name }.ConnectionString;
        await OwnerAsync(owner, $"""
            {OxbowSql.Sql}
            {MeterConnectionsDb.Sql}
            {PostgresFixture.Held<MeterConnectionsDb>()}
            create table fill_projects (id text primary key, organization text not null);
            {LeveeSchema.ParentIsolation("fill_projects", "organization")}
            {LeveeSchema.ScopeParents("fill_projects", "id", "organization")}
            {PostgresFixture.Grants}
            select set_config('levee.platform', 'on', true);
            insert into fill_projects values ('{tenant}', '{PinnedFill.Organization}');
            """);
        await using var connection = new NpgsqlConnection(owner);
        await connection.OpenAsync(Ct);
        await using var transaction = await connection.BeginTransactionAsync(Ct);
        await LeveeOwner.AcrossScopesAsync(transaction, Ct);
        await LeveeOwner.GrantMembershipAsync(transaction, tenant, PinnedFill.Subject, ["reader"], Ct);
        await transaction.CommitAsync(Ct);
        return new(app, owner);
    }

    private static async Task OwnerAsync(string owner, string sql)
    {
        await using var connection = new NpgsqlConnection(owner);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(Ct);
    }

    private static async Task<long> BilledAsync(FillDatabase db)
    {
        await using var connection = new NpgsqlConnection(db.Owner);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand("select count(*) from levee_billed_send", connection);
        return (long)(await command.ExecuteScalarAsync(Ct))!;
    }

    private IHost PinnedFillHost(FillDatabase fill, FillDatabase? elsewhere = null) => Build(app: fill.App, elsewhere: elsewhere?.App,
        levee: o => o.Membership(m => m.Role("reader", "member")), more: s => s.AddSingleton<IAccessPolicy, PinnedFillAccess>());

    /// <summary>The platform's meter account, sealed on the shared table of the database the call's route reaches.</summary>
    private async Task<Guid> ConnectPlatformOnAsync(Dispatcher dispatcher, bool elsewhere)
    {
        using var _ = ConnectionRoute.To(elsewhere);
        return await ConnectPlatformAsync(dispatcher, PlatformTable.Shared, "platform-key");
    }

    [Theory]
    [InlineData(SharedRateVia.NestedMember)]
    [InlineData(SharedRateVia.NestedHeld)]
    public async Task A_read_held_to_a_member_or_a_parent_under_a_fill_on_its_database_sends_the_platforms_credential_in_one_snapshot(SharedRateVia via)
    {
        var tenant = $"t{Guid.CreateVersion7():N}";
        var fill = await FillDatabaseAsync(tenant);
        using var host = PinnedFillHost(fill);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var connection = await ConnectPlatformOnAsync(dispatcher, elsewhere: false);
        var point = $"zip-{Guid.CreateVersion7():N}";
        _wire.Answers(point, 7m);

        var read = await dispatcher.SendAsync(new ReadSharedRate(point, connection, via, tenant), Platform, Ct);

        Assert.Equal(7m, read.Value);
        Assert.Equal(("platform-acct", "platform-key"), Assert.Single(_wire.Accounts));
        Assert.Equal("repeatable read", PinnedFill.Isolation[point]);
        Assert.Equal(1, await BilledAsync(fill));
    }

    /// <summary>
    /// The table's policy changed while the read runs: the change waits on the fill's lock, held since before the read's snapshot,
    /// so the read proves the policy still in force; once the change commits, the same credential is no platform table's.
    /// </summary>
    [Theory]
    [InlineData(SharedRateVia.NestedMember)]
    [InlineData(SharedRateVia.NestedHeld)]
    public async Task A_policy_change_waits_for_a_held_read_under_a_fill_and_its_credential_is_refused_once_it_commits(SharedRateVia via)
    {
        var tenant = $"t{Guid.CreateVersion7():N}";
        var fill = await FillDatabaseAsync(tenant);
        using var host = PinnedFillHost(fill);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var connection = await ConnectPlatformOnAsync(dispatcher, elsewhere: false);
        var point = $"zip-{Guid.CreateVersion7():N}";
        var held = PinnedFill.Held[point] = (new(TaskCreationOptions.RunContinuationsAsynchronously), new(TaskCreationOptions.RunContinuationsAsynchronously));
        _wire.Answers(point, 7m);

        var reading = dispatcher.SendAsync(new ReadSharedRate(point, connection, via, tenant), Platform, Ct);
        await held.Reached.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        // A policy of the app's own beside Levee's: the table is no longer one only the platform writes.
        var changing = OwnerAsync(fill.Owner, $"create policy probe_beside on {MeterConnectionsDb.PlatformTable} for select using (true)");
        await StepHosts.EventuallyAsync(async () => await WaitingOnAsync(fill, MeterConnectionsDb.PlatformTable) > 0);
        held.Go.SetResult();
        var read = await reading;
        await changing.WaitAsync(TimeSpan.FromSeconds(30), Ct);

        Assert.Equal(7m, read.Value);
        Assert.Single(_wire.Accounts);
        var again = $"zip-{Guid.CreateVersion7():N}";
        var refused = await dispatcher.SendAsync(new ReadSharedRate(again, connection, via, tenant), Platform, Ct);
        Assert.Equal(LeveeErrors.Internal, refused.Error?.Code);
        Refused("a read kept AcrossScopes");
        Assert.Single(_wire.Accounts);
        Assert.Equal(1, await BilledAsync(fill));
    }

    /// <summary>
    /// On another database than the fill's, nothing held the table's policy since the read's snapshot was taken, so what it
    /// proved there is withheld: refused before anything is opened, sent or recorded, saying why.
    /// </summary>
    [Theory]
    [InlineData(SharedRateVia.NestedMemberElsewhere)]
    [InlineData(SharedRateVia.NestedHeldElsewhere)]
    public async Task A_read_held_to_a_member_or_a_parent_under_a_fill_on_another_database_is_refused_the_platforms_credential(SharedRateVia via)
    {
        var tenant = $"t{Guid.CreateVersion7():N}";
        var fill = await FillDatabaseAsync(tenant);
        var elsewhere = await FillDatabaseAsync(tenant);
        using var host = PinnedFillHost(fill, elsewhere);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var connection = await ConnectPlatformOnAsync(dispatcher, elsewhere: true);
        var point = $"zip-{Guid.CreateVersion7():N}";

        var refused = await dispatcher.SendAsync(new ReadSharedRate(point, connection, via, tenant), Platform, Ct);

        Assert.Equal(LeveeErrors.Internal, refused.Error?.Code);
        Assert.Equal("repeatable read", PinnedFill.Isolation[point]);
        Refused("no read it was sent under held the table there since before then: probe.meter_rate_shared, the read kept AcrossScopes it's sent under");
        Assert.Empty(_wire.Sent);
        Assert.Equal(0, await BilledAsync(elsewhere));
    }

    /// <summary>A platform read the fill sends on that other database locks the table as it begins, so a held read it sends there proves it.</summary>
    [Fact]
    public async Task A_held_read_under_a_fill_on_another_database_sends_where_a_read_between_holds_the_table_there()
    {
        var tenant = $"t{Guid.CreateVersion7():N}";
        var fill = await FillDatabaseAsync(tenant);
        var elsewhere = await FillDatabaseAsync(tenant);
        using var host = PinnedFillHost(fill, elsewhere);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var connection = await ConnectPlatformOnAsync(dispatcher, elsewhere: true);
        var point = $"zip-{Guid.CreateVersion7():N}";
        _wire.Answers(point, 7m);

        var read = await dispatcher.SendAsync(new ReadSharedRate(point, connection, SharedRateVia.NestedHeldThroughPlatformElsewhere, tenant), Platform, Ct);

        Assert.Equal(7m, read.Value);
        Assert.Equal("repeatable read", PinnedFill.Isolation[point]);
        Assert.Single(_wire.Accounts);
        Assert.Equal(1, await BilledAsync(elsewhere));
    }

    /// <summary>The backends waiting for a lock on <paramref name="table"/>.</summary>
    private static async Task<long> WaitingOnAsync(FillDatabase db, string table)
    {
        await using var connection = new NpgsqlConnection(db.Owner);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(
            $"select count(*) from pg_locks l where l.locktype = 'relation' and l.relation = '{table}'::regclass and not l.granted", connection);
        return (long)(await command.ExecuteScalarAsync(Ct))!;
    }
}
