using Npgsql;

namespace Levee.IntegrationTests;

/// <summary>
/// The partitions a member reaches, read for a consent page: their own and those under an organization of theirs, once each, in
/// one order a page continues from, the organization named only where it's theirs. As the runtime role.
/// </summary>
public sealed partial class ParentMembershipTests
{
    private static async Task<List<string>> ReachAsync(string app, string subject, string sql, string scope = "", Func<NpgsqlConnection, NpgsqlTransaction, Task>? before = null)
    {
        var (connection, transaction) = await AsMemberAsync(app, subject, scope, readOnly: true);
        await using (connection)
        {
            if (before is not null)
            {
                await before(connection, transaction);
            }
            await using var read = new NpgsqlCommand($"select partition || '|' || coalesce(parent, '-') || '|' || direct from {sql}", connection, transaction);
            await using var reader = await read.ExecuteReaderAsync(Ct);
            List<string> rows = [];
            while (await reader.ReadAsync(Ct))
            {
                rows.Add(reader.GetString(0));
            }
            return rows;
        }
    }

    private const string Everything = "public.levee_membership_reach(null, null, null, null, 100)";

    [Fact]
    public async Task A_member_reaches_their_own_partitions_and_their_organizations_once_each_in_the_order_a_page_continues_from()
    {
        var db = await DatabaseAsync();
        await OwnerAsync(db.Owner, $"select set_config('levee.platform', 'on', true); insert into projects values ('a:b', '{Acme}'), (' ', '{Acme}'), ('apollo', '{Acme}')");

        // Through the organization alone; their own first, and the organization named beside it where it's theirs too; never
        // the organization of a partition of theirs they're no member of; never a key no transaction can be in.
        Assert.Equal(["apollo|acme|false", "comet|acme|false", "rocket|acme|false"], await ReachAsync(db.App, "ada", Everything));
        Assert.Equal(["rocket|acme|true", "apollo|acme|false", "comet|acme|false"], await ReachAsync(db.App, "bo", Everything));
        Assert.Equal(["rocket|-|true"], await ReachAsync(db.App, "cy", Everything));
        Assert.Equal(["zephyr|globex|false"], await ReachAsync(db.App, "dee", Everything));
        Assert.Empty(await ReachAsync(db.App, "nobody", Everything));

        // Their own, every one; the rest a page at a time, at most its limit, the next continuing after the last one.
        Assert.Equal(["rocket|acme|true"], await ReachAsync(db.App, "bo", "public.levee_membership_reach(null, true, null, null, null)"));
        Assert.Equal(["apollo|acme|false", "comet|acme|false"], await ReachAsync(db.App, "bo", "public.levee_membership_reach(null, false, null, null, null)"));
        Assert.Equal(["apollo|acme|false"], await ReachAsync(db.App, "ada", "public.levee_membership_reach(null, false, null, null, 1)"));
        Assert.Equal(["comet|acme|false", "rocket|acme|false"], await ReachAsync(db.App, "ada", "public.levee_membership_reach(null, false, 'acme', 'apollo', 5)"));
        Assert.Empty(await ReachAsync(db.App, "ada", "public.levee_membership_reach(null, false, null, null, 0)"));

        // Named: those of them it reaches, none else.
        Assert.Equal(["rocket|acme|false"], await ReachAsync(db.App, "ada", "public.levee_membership_reach(array['rocket', 'zephyr', 'a:b'], null, null, null, 5)"));
    }

    [Fact]
    public async Task A_members_reach_is_read_only_in_their_own_transaction_at_no_partition_and_no_parent()
    {
        var db = await DatabaseAsync();

        Assert.Empty(await ReachAsync(db.App, "bo", Everything, scope: Rocket));
        Assert.Empty(await ReachAsync(db.App, "cy", Everything,
            before: async (c, t) => Assert.Equal(true, await ScalarAsync(c, t, $"select public.levee_scope_parent_pin_level('{Acme}')"))));
        Assert.Empty(await ReachAsync(db.App, "ada", Everything,
            before: async (c, t) => await ScalarAsync(c, t, $"select o_roles from public.levee_parent_membership_pin('{Acme}')")));
        Assert.Empty(await ReachAsync(db.App, "ada", Everything,
            before: async (c, t) => await ScalarAsync(c, t, "select set_config('levee.platform', 'on', true), set_config('levee.membered', '', true)")));
        Assert.Empty(await ReachAsync(db.App, "", Everything));

        // The function alone: the runtime role reads neither table it reads.
        var (connection, transaction) = await AsMemberAsync(db.App, "ada", "", readOnly: true);
        await using (connection)
        {
            var refused = await Assert.ThrowsAsync<PostgresException>(() => ScalarAsync(connection, transaction, "select count(*) from public.levee_scope_parent"));
            Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, refused.SqlState);
        }
    }
}
