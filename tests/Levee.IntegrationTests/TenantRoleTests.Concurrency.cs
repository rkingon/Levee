using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Levee.IntegrationTests;

/// <summary>The lifecycle's races, two transactions at once as the runtime role (and the platform's move as the table's owner).</summary>
public sealed partial class TenantRoleTests
{
    private static async Task<(NpgsqlConnection Connection, NpgsqlTransaction Transaction)> AsMemberAsync(string app, string subject, string scope)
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
        await using var pin = new NpgsqlCommand("select count(*) from public.levee_membership_pin_inherited()", connection, transaction);
        await pin.ExecuteNonQueryAsync(Ct);
        return (connection, transaction);
    }

    private static async Task<(NpgsqlConnection Connection, NpgsqlTransaction Transaction)> AsOwnerAsync(Database db)
    {
        var connection = new NpgsqlConnection(db.Owner);
        await connection.OpenAsync(Ct);
        return (connection, await connection.BeginTransactionAsync(Ct));
    }

    private static async Task<object?> ScalarAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, string sql)
    {
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        return await command.ExecuteScalarAsync(Ct);
    }

    private static async Task<Guid> DefinedAsync(Database db, string name, params string[] holders)
    {
        using var host = Build(db);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var role = (await dispatcher.SendAsync(new DefineRole(Solo, name, ["leads.read", "leads.assign"]), new Person("sol"), Ct)).Value;
        foreach (var holder in holders)
        {
            Assert.True((await dispatcher.SendAsync(new GrantRoles(Solo, holder, ["reader", role.ToString()]), new Person("sol"), Ct)).IsSuccess);
        }
        return role;
    }

    /// <summary>A definition at a partition the pin found standalone holds its first parent off until it commits: the role is the partition's.</summary>
    [Fact]
    public async Task A_definition_holds_off_a_first_parent_until_it_commits_and_its_role_stays_the_partitions()
    {
        var db = await DatabaseAsync();
        var (defining, definingTx) = await AsMemberAsync(db.App, "sol", Solo);
        await using (defining)
        {
            Assert.Equal(DBNull.Value, await ScalarAsync(defining, definingTx, "select public.levee_tenant_role_define(gen_random_uuid(), 'Early', array['leads.read'])"));
            var (moving, movingTx) = await AsOwnerAsync(db);
            await using (moving)
            {
                var attach = ScalarAsync(moving, movingTx, $"insert into projects values ('{Solo}', '{Acme}')");
                await Task.Delay(300, Ct);
                Assert.False(attach.IsCompleted);
                await definingTx.CommitAsync(Ct);
                await attach;
                await movingTx.CommitAsync(Ct);
            }
        }

        Assert.Equal(Solo, await OwnerScalarAsync(db, "select partition from levee_tenant_role where name = 'Early'"));
    }

    /// <summary>A first parent attached while a definition waits for it: the definition looks again, and is the parent's to make.</summary>
    [Fact]
    public async Task A_definition_waiting_on_a_first_parent_looks_again_and_is_refused()
    {
        var db = await DatabaseAsync();
        var (moving, movingTx) = await AsOwnerAsync(db);
        await using (moving)
        {
            await ScalarAsync(moving, movingTx, $"insert into projects values ('{Solo}', '{Acme}')");
            var (defining, definingTx) = await AsMemberAsync(db.App, "sol", Solo);
            await using (defining)
            {
                var define = ScalarAsync(defining, definingTx, "select public.levee_tenant_role_define(gen_random_uuid(), 'Late', array['leads.read'])");
                await Task.Delay(300, Ct);
                Assert.False(define.IsCompleted);
                await movingTx.CommitAsync(Ct);
                Assert.Equal("at_parent", await define);
            }
        }

        Assert.Equal(0L, await OwnerScalarAsync(db, "select count(*) from levee_tenant_role"));
    }

    /// <summary>
    /// A member's write in a partition under a parent holds its mapping row, which a move waits for; a definition there is refused at
    /// once, never waiting behind the move that waits for it.
    /// </summary>
    [Fact]
    public async Task A_definition_during_a_move_of_a_partition_under_a_parent_is_refused_at_once()
    {
        var db = await DatabaseAsync();
        await OwnerAsync(db.Owner, $"insert into levee_membership (partition, subject, declared_roles) values ('{Rocket}', 'rex', array['owner'])");
        var (writing, writingTx) = await AsMemberAsync(db.App, "rex", Rocket);
        await using (writing)
        {
            var (moving, movingTx) = await AsOwnerAsync(db);
            await using (moving)
            {
                var move = ScalarAsync(moving, movingTx, $"update projects set organization_id = 'globex' where id = '{Rocket}'");
                await Task.Delay(300, Ct);
                Assert.False(move.IsCompleted);
                var define = ScalarAsync(writing, writingTx, "select public.levee_tenant_role_define(gen_random_uuid(), 'Rocket''s', array['leads.read'])");
                Assert.Same(define, await Task.WhenAny(define, Task.Delay(2000, Ct)));
                Assert.Equal("at_parent", await define);
                await writingTx.CommitAsync(Ct);
                await move;
                await movingTx.CommitAsync(Ct);
            }
        }
    }

    /// <summary>A member's write holds the roles it was pinned with, so an edit waits for its commit, and the next call holds the edit.</summary>
    [Fact]
    public async Task An_edit_waits_for_a_write_its_role_admitted_and_the_next_pin_holds_it()
    {
        var db = await DatabaseAsync();
        var role = await DefinedAsync(db, "Dispatcher", "dan");

        var (writing, writingTx) = await AsMemberAsync(db.App, "dan", Solo);
        await using (writing)
        {
            var (editing, editingTx) = await AsMemberAsync(db.App, "sol", Solo);
            await using (editing)
            {
                var edit = ScalarAsync(editing, editingTx, $"select public.levee_tenant_role_edit('{role}', 'Dispatcher', array['leads.read'])");
                await Task.Delay(300, Ct);
                Assert.False(edit.IsCompleted);
                await writingTx.CommitAsync(Ct);
                Assert.Equal(DBNull.Value, await edit);
                await editingTx.CommitAsync(Ct);
            }
        }

        var (next, nextTx) = await AsMemberAsync(db.App, "dan", Solo);
        await using (next)
        {
            Assert.Equal("leads.read", await ScalarAsync(next, nextTx, "select array_to_string(o_tenant_access, ',') from public.levee_membership_pin_inherited()"));
        }
    }

    /// <summary>Two editors who each hold the role they edit: one waits on the other's hold, and Postgres takes one back, retryable.</summary>
    [Fact]
    public async Task Two_editors_holding_the_role_they_edit_collide_and_one_is_taken_back()
    {
        var db = await DatabaseAsync();
        var role = await DefinedAsync(db, "Dispatcher", "dan", "dot");

        var (first, firstTx) = await AsMemberAsync(db.App, "dan", Solo);
        var (second, secondTx) = await AsMemberAsync(db.App, "dot", Solo);
        await using (first)
        await using (second)
        {
            var one = ScalarAsync(first, firstTx, $"select public.levee_tenant_role_edit('{role}', 'One', array['leads.read'])");
            await Task.Delay(300, Ct);
            var two = ScalarAsync(second, secondTx, $"select public.levee_tenant_role_edit('{role}', 'Two', array['leads.read'])");
            var outcomes = await Task.WhenAll(Outcome(one), Outcome(two));

            Assert.Contains(PostgresErrorCodes.DeadlockDetected, outcomes);
            Assert.Contains("edited", outcomes);
        }

        static async Task<string> Outcome(Task<object?> edit)
        {
            try
            {
                await edit;
                return "edited";
            }
            catch (PostgresException collided)
            {
                return collided.SqlState;
            }
        }
    }

    /// <summary>A grant holds the role it names, so a removal waits for it and then finds it held.</summary>
    [Fact]
    public async Task A_removal_waits_for_a_grant_of_its_role_and_then_finds_it_held()
    {
        var db = await DatabaseAsync();
        var role = await DefinedAsync(db, "Dispatcher");

        var (granting, grantingTx) = await AsMemberAsync(db.App, "sol", Solo);
        await using (granting)
        {
            await ScalarAsync(granting, grantingTx, $"select public.levee_membership_grant('dan', array['reader'], array['{role}']::uuid[], 'owner')");
            var (removing, removingTx) = await AsMemberAsync(db.App, "sol", Solo);
            await using (removing)
            {
                var remove = ScalarAsync(removing, removingTx, $"select public.levee_tenant_role_delete('{role}')");
                await Task.Delay(300, Ct);
                Assert.False(remove.IsCompleted);
                await grantingTx.CommitAsync(Ct);
                Assert.Equal("held", await remove);
            }
        }
    }

    /// <summary>A removal holds its role, so a grant of it waits, and then finds no such role to grant.</summary>
    [Fact]
    public async Task A_grant_waiting_on_a_removal_of_its_role_is_refused()
    {
        var db = await DatabaseAsync();
        var role = await DefinedAsync(db, "Dispatcher");

        var (removing, removingTx) = await AsMemberAsync(db.App, "sol", Solo);
        await using (removing)
        {
            Assert.Equal(DBNull.Value, await ScalarAsync(removing, removingTx, $"select public.levee_tenant_role_delete('{role}')"));
            var (granting, grantingTx) = await AsMemberAsync(db.App, "sol", Solo);
            await using (granting)
            {
                var grant = ScalarAsync(granting, grantingTx, $"select public.levee_membership_grant('dan', array['reader'], array['{role}']::uuid[], 'owner')");
                await Task.Delay(300, Ct);
                Assert.False(grant.IsCompleted);
                await removingTx.CommitAsync(Ct);
                Assert.Equal("LV011", (await Assert.ThrowsAsync<PostgresException>(() => grant)).SqlState);
            }
        }
    }
}
