using Levee.EntityFrameworkCore;
using Levee.Generated;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;

namespace Levee.IntegrationTests;

/// <summary>
/// A subject in many scopes: membership is Levee's table, which the dispatcher and row-level security both read, so a
/// partition's operation admits only its members whose role grants it, with no admission of the app's, and a membership
/// commits with the write that grants it. As the runtime role, never the owner.
/// </summary>
public sealed partial class MembershipTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private const string Acme = "acme";
    private const string Globex = "globex";

    private sealed record Database(string Owner, string App);

    /// <summary>Two workspaces' notes, held to each workspace's partition; ada owns acme, bo reads there, cy owns globex.</summary>
    private async Task<Database> DatabaseAsync()
    {
        var name = $"membership_{Guid.CreateVersion7():N}";
        var app = await postgres.DatabaseAsync(name);
        var owner = new NpgsqlConnectionStringBuilder(postgres.Owner) { Database = name }.ConnectionString;
        await OwnerAsync(owner, $"""
            create table member_notes (id uuid primary key, workspace text not null, text text not null);
            {LeveeSchema.PartitionIsolation("member_notes", "workspace")}
            {LeveeSchema.Grants("app")}
            select set_config('levee.platform', 'on', true);
            insert into member_notes values (gen_random_uuid(), '{Acme}', 'one'), (gen_random_uuid(), '{Acme}', 'two'), (gen_random_uuid(), '{Globex}', 'three');
            """);
        await BootstrapAsync(owner, Acme, "ada", "owner");
        await BootstrapAsync(owner, Acme, "bo", "reader");
        await BootstrapAsync(owner, Globex, "cy", "owner");
        return new(owner, app);
    }

    private static async Task<bool> BootstrapAsync(string owner, string partition, string subject, string role)
    {
        await using var connection = new NpgsqlConnection(owner);
        await connection.OpenAsync(Ct);
        await using var transaction = await connection.BeginTransactionAsync(Ct);
        var made = await LeveeOwner.GrantMembershipAsync(transaction, partition, subject, [role], Ct);
        await transaction.CommitAsync(Ct);
        return made;
    }

    private static async Task OwnerAsync(string owner, string sql)
    {
        await using var connection = new NpgsqlConnection(owner);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(Ct);
    }

    private static async Task<string> MembersAsync(Database db, string partition)
    {
        await using var connection = new NpgsqlConnection(db.Owner);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(
            $"select coalesce(string_agg(subject || ':' || array_to_string(declared_roles, ','), ',' order by subject), '') from levee_membership where partition = '{partition}'", connection);
        return (string)(await command.ExecuteScalarAsync(Ct))!;
    }

    private static IHost Build(Database db)
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration["Sample:BannedWords"] = "none";
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(db.App));
        builder.Services.AddLeveeOperations(builder.Configuration, o => o.Membership(m => m
            .Role("owner", "member.read", "member.write", "member.admin")
            .Role("writer", "member.read", "member.write")
            .Role("reader", "member.read")
            .Role("noter", "member.write")));
        builder.Services.AddDbContext<MembershipDb>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));
        builder.Services.AddLeveePostgres<MembershipDb>();
        builder.Services.AddSingleton<IAccessPolicy, MembershipAccess>();
        return builder.Build();
    }

    [Fact]
    public async Task A_partitions_operation_admits_its_members_by_what_their_role_grants()
    {
        var db = await DatabaseAsync();
        using var host = Build(db);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();

        var owner = await dispatcher.SendAsync(new ReadMemberNotes(Acme), new Person("ada"), Ct);
        var reader = await dispatcher.SendAsync(new ReadMemberNotes($"{Acme}:test"), new Person("bo"), Ct);
        var readerWrites = await dispatcher.SendAsync(new AddMemberNote(Acme, "no"), new Person("bo"), Ct);
        var ownerWrites = await dispatcher.SendAsync(new AddMemberNote(Acme, "three"), new Person("ada"), Ct);
        var elsewhere = await dispatcher.SendAsync(new ReadMemberNotes(Globex), new Person("ada"), Ct);
        var stranger = await dispatcher.SendAsync(new ReadMemberNotes(Acme), new Person("zed"), Ct);
        var everywhere = await dispatcher.SendAsync(new EveryMemberNote(), new Person("ada"), Ct);

        Assert.Equal(new MemberSeen(2, "owner"), owner.Value);
        // A member of a partition is one in each of its subscopes.
        Assert.Equal(new MemberSeen(2, "reader"), reader.Value);
        Assert.Equal(LeveeErrors.RoleRefused, readerWrites.Error?.Code);
        Assert.True(ownerWrites.IsSuccess, ownerWrites.Error?.Message);
        Assert.Equal([LeveeErrors.NotAMember, LeveeErrors.NotAMember, LeveeErrors.NotAMember], new[] { elsewhere.Error, stranger.Error, everywhere.Error }.Select(e => e?.Code));
    }

    [Fact]
    public async Task A_membership_commits_or_rolls_back_with_the_declared_write_that_grants_it()
    {
        var db = await DatabaseAsync();
        using var host = Build(db);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();

        var failed = await dispatcher.SendAsync(new GrantMember(Acme, "dee", "writer", Fail: true), new Person("ada"), Ct);
        var granted = await dispatcher.SendAsync(new GrantMember(Acme, "eve", "writer"), new Person("ada"), Ct);
        var byReader = await dispatcher.SendAsync(new GrantMember(Acme, "fay", "owner"), new Person("bo"), Ct);
        var bySystem = await dispatcher.SendAsync(new GrantMember(Globex, "gus", "reader"), new SystemPrincipal("provisioning"), Ct);
        var writes = await dispatcher.SendAsync(new AddMemberNote(Acme, "by eve"), new Person("eve"), Ct);
        var outside = await dispatcher.SendAsync(new GrantMemberOutside(Acme, "hal", "writer"), new Person("ada"), Ct);

        Assert.Equal("probe.failed", failed.Error?.Code);
        Assert.Equal(MembershipChecks.OutsidePartition.Format("membership.grant_outside", "grant writer", "without declaring a write",
            "change memberships in a partition's write (IScopedOperation, Effects.Write), or an organization's in a member's write at its level (Level = ScopeLevel.Parent, IParentScopedOperation)"),
            outside.Value);
        Assert.True(granted.IsSuccess, granted.Error?.Message);
        Assert.Equal(LeveeErrors.RoleRefused, byReader.Error?.Code);
        Assert.True(bySystem.IsSuccess, bySystem.Error?.Message);
        Assert.True(writes.IsSuccess, writes.Error?.Message);
        Assert.Equal("ada:owner,bo:reader,eve:writer", await MembersAsync(db, Acme));
        Assert.Equal("cy:owner,gus:reader", await MembersAsync(db, Globex));
        var listed = await dispatcher.SendAsync(new ListMembers(Acme), new Person("bo"), Ct);
        Assert.Equal(["ada:owner", "bo:reader", "eve:writer"], listed.Value.Select(m => $"{m.Subject}:{m.Role}"));
    }

    [Fact]
    public async Task No_change_leaves_a_partition_without_its_top_role()
    {
        var db = await DatabaseAsync();
        using var host = Build(db);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();

        var leaving = await dispatcher.SendAsync(new RevokeMember(Acme, "ada"), new Person("ada"), Ct);
        var demoted = await dispatcher.SendAsync(new GrantMember(Acme, "ada", "reader"), new Person("ada"), Ct);
        var second = await dispatcher.SendAsync(new GrantMember(Acme, "bo", "owner"), new Person("ada"), Ct);
        var leavesNow = await dispatcher.SendAsync(new RevokeMember(Acme, "ada"), new Person("ada"), Ct);
        var nobody = await dispatcher.SendAsync(new RevokeMember(Acme, "zed"), new Person("bo"), Ct);

        Assert.Equal([LeveeErrors.LastOwner, LeveeErrors.LastOwner], new[] { leaving.Error, demoted.Error }.Select(e => e?.Code));
        Assert.StartsWith("It would leave no one holding the top role in a partition or an organization", leaving.Error?.Message, StringComparison.Ordinal);
        Assert.True(second.IsSuccess, second.Error?.Message);
        Assert.True(leavesNow.Value);
        Assert.False(nobody.Value);
        Assert.Equal("bo:owner", await MembersAsync(db, Acme));
        // The owner's bootstrap keeps what's there: run again, it demotes no one.
        Assert.False(await BootstrapAsync(db.Owner, Acme, "bo", "reader"));
        Assert.Equal("bo:owner", await MembersAsync(db, Acme));
    }

    [Fact]
    public async Task A_member_lists_its_own_partitions_before_its_in_one_and_never_anothers()
    {
        var db = await DatabaseAsync();
        await BootstrapAsync(db.Owner, Globex, "ada", "reader");
        using var host = Build(db);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();

        var mine = await dispatcher.SendAsync(new MyMemberships(), new Person("ada"), Ct);
        var none = await dispatcher.SendAsync(new MyMemberships(), new Person("zed"), Ct);
        var fromWithin = await dispatcher.SendAsync(new MyMembershipsFrom(Acme), new Person("ada"), Ct);

        Assert.Equal(["acme:owner", "globex:reader"], mine.Value.Select(m => $"{m.Workspace}:{m.Role}"));
        Assert.Empty(none.Value);
        Assert.Equal(LeveeErrors.Internal, fromWithin.Error?.Code);
    }

    [Fact]
    public async Task What_Levee_records_for_a_member_removed_since_is_refused_not_thrown()
    {
        var db = await DatabaseAsync();
        using var host = Build(db);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();

        // A job's end, decided in its scope as its caller: a member no longer there is a durable refusal, recorded as such.
        var removed = await dispatcher.InUnitOrRefusedAsync(new WorkScope(Acme, ReadOnly: false), new Person("zed"), "a job's end", (_, _) => Task.FromResult(true), Ct);
        var member = await dispatcher.InUnitOrRefusedAsync(new WorkScope(Acme, ReadOnly: false), new Person("ada"), "a job's end", (_, _) => Task.FromResult(true), Ct);

        Assert.Equal(LeveeErrors.NotAMember, removed.Error?.Code);
        Assert.True(member.Value);
    }

    /// <summary>A transaction as the runtime role, its settings set as the unit of work sets them for a member.</summary>
    private static async Task<(NpgsqlConnection Connection, NpgsqlTransaction Transaction)> AsMemberAsync(string app, string subject, string scope, bool pin)
    {
        var connection = new NpgsqlConnection(app);
        await connection.OpenAsync(Ct);
        var transaction = await connection.BeginTransactionAsync(Ct);
        await using (var set = new NpgsqlCommand("""
            select set_config('levee.scope', $1, true), set_config('levee.platform', 'off', true), set_config('levee.subject', $2, true),
              set_config('levee.membered', 'on', true), set_config('levee.member', '', true)
            """, connection, transaction))
        {
            set.Parameters.Add(new NpgsqlParameter { Value = scope });
            set.Parameters.Add(new NpgsqlParameter { Value = subject });
            await set.ExecuteNonQueryAsync(Ct);
        }
        if (pin)
        {
            await using var pinned = new NpgsqlCommand("select count(*) from public.levee_membership_pin_inherited()", connection, transaction);
            await pinned.ExecuteScalarAsync(Ct);
        }
        return (connection, transaction);
    }

    private static async Task<object?> ScalarAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, string sql)
    {
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        return await command.ExecuteScalarAsync(Ct);
    }

    [Fact]
    public async Task The_database_holds_a_member_out_of_a_partition_its_membership_didnt_pin()
    {
        var db = await DatabaseAsync();

        var (pinned, pinnedTx) = await AsMemberAsync(db.App, "ada", Acme, pin: true);
        await using (pinned)
        {
            Assert.Equal(2L, await ScalarAsync(pinned, pinnedTx, "select count(*) from member_notes"));
        }
        // Scoped as a member and never pinned (a path that skipped the dispatcher): no partition's rows, and never every one's.
        var (unpinned, unpinnedTx) = await AsMemberAsync(db.App, "ada", Acme, pin: false);
        await using (unpinned)
        {
            Assert.Equal(0L, await ScalarAsync(unpinned, unpinnedTx, "select count(*) from member_notes"));
            await ScalarAsync(unpinned, unpinnedTx, "select set_config('levee.platform', 'on', true)");
            Assert.Equal(0L, await ScalarAsync(unpinned, unpinnedTx, "select count(*) from member_notes"));
        }
        // A stranger's pin pins nothing.
        var (stranger, strangerTx) = await AsMemberAsync(db.App, "zed", Acme, pin: true);
        await using (stranger)
        {
            Assert.Equal(0L, await ScalarAsync(stranger, strangerTx, "select count(*) from member_notes"));
        }
        // The runtime role reaches the table through Levee's functions alone.
        var (direct, directTx) = await AsMemberAsync(db.App, "ada", Acme, pin: true);
        await using (direct)
        {
            var denied = await Assert.ThrowsAsync<PostgresException>(() => ScalarAsync(direct, directTx, "select count(*) from levee_membership"));
            Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, denied.SqlState);
        }
    }

    [Fact]
    public async Task Concurrent_changes_take_turns_and_never_leave_a_partition_ownerless()
    {
        var db = await DatabaseAsync();
        await using var first = new NpgsqlConnection(db.App);
        await using var second = new NpgsqlConnection(db.App);
        await using var third = new NpgsqlConnection(db.App);
        foreach (var connection in new[] { first, second, third })
        {
            await connection.OpenAsync(Ct);
        }

        // As callers that aren't members, so no membership's own pin orders them: the partition's turn alone does.
        async Task<NpgsqlTransaction> InAcmeAsync(NpgsqlConnection connection)
        {
            var transaction = await connection.BeginTransactionAsync(Ct);
            await ScalarAsync(connection, transaction, $"select set_config('levee.scope', '{Acme}', true), set_config('levee.platform', 'off', true)");
            return transaction;
        }
        var replacing = await InAcmeAsync(first);
        await ScalarAsync(first, replacing, "select public.levee_membership_grant('b1', array['owner'], array[]::uuid[], 'owner')");
        await ScalarAsync(first, replacing, "select public.levee_membership_grant('c1', array['owner'], array[]::uuid[], 'owner')");
        await ScalarAsync(first, replacing, "select public.levee_membership_revoke('ada', 'owner')");
        var removingB = await InAcmeAsync(second);
        var removingC = await InAcmeAsync(third);
        var b = ScalarAsync(second, removingB, "select public.levee_membership_revoke('b1', 'owner')");
        var c = ScalarAsync(third, removingC, "select public.levee_membership_revoke('c1', 'owner')");
        await Task.Delay(200, Ct);
        Assert.False(b.IsCompleted || c.IsCompleted);
        await replacing.CommitAsync(Ct);

        // Whichever took the turn first commits, then the other counts what it left.
        var outcomes = new List<string>();
        var pending = new List<(Task<object?> Removal, NpgsqlTransaction Transaction)> { (b, removingB), (c, removingC) };
        while (pending.Count > 0)
        {
            var done = await Task.WhenAny(pending.Select(p => p.Removal));
            var (removal, transaction) = pending.Single(p => p.Removal == done);
            pending.RemoveAll(p => p.Removal == done);
            try
            {
                await removal;
                await transaction.CommitAsync(Ct);
                outcomes.Add("removed");
            }
            catch (PostgresException e) when (e.SqlState == "LV001")
            {
                await transaction.RollbackAsync(Ct);
                outcomes.Add("last owner");
            }
        }

        Assert.Equal(["last owner", "removed"], outcomes.Order(StringComparer.Ordinal));
        Assert.Contains(await MembersAsync(db, Acme), new[] { "b1:owner,bo:reader", "bo:reader,c1:owner" });
    }
}
