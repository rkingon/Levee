using Levee.EntityFrameworkCore;
using Npgsql;

namespace Levee.IntegrationTests;

/// <summary>
/// Levee's scope functions are the runtime role's and their owner's alone: a login of the database's other than Levee's, granted
/// SELECT on an isolated table (a reporting or CDC reader), reads none of its rows whatever scope settings it sets, since every
/// policy reads the scope through them. Each of Levee's own roles reads what it did before, as itself. A fixture of its own:
/// it makes roles, and one case gives PUBLIC a grant until it takes it back.
/// </summary>
public sealed class ScopeFunctionTests(OwnPostgresFixture postgres) : IClassFixture<OwnPostgresFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private const string Password = "reader";

    /// <summary>A login of its own, granted usage on the schema and SELECT on <paramref name="tables"/>, and nothing of Levee's.</summary>
    private async Task<(string Role, string Login)> ReaderAsync(params string[] tables)
    {
        var role = $"reader_{Guid.CreateVersion7():N}"[..30];
        await postgres.ExecuteAsync($"""
            create role {role} login password '{Password}' nosuperuser nobypassrls nocreaterole nocreatedb;
            grant usage on schema public to {role};
            grant select on {string.Join(", ", tables)} to {role};
            """);
        return (role, new NpgsqlConnectionStringBuilder(postgres.Owner) { Username = role, Password = Password }.ConnectionString);
    }

    /// <summary>Two tenants' notes, written as the platform: <paramref name="tenant"/>'s and another's.</summary>
    private Task SeedAsync(string tenant) => postgres.ExecuteAsync($"""
        begin;
        select set_config('levee.platform', 'on', true);
        insert into notes values (gen_random_uuid(), '{tenant}', 'kept', now()), (gen_random_uuid(), 'other_{tenant}', 'kept', now());
        commit;
        """);

    private static async Task<long> CountAsync(string login, string sql, string scope, bool platform)
    {
        await using var connection = new NpgsqlConnection(login);
        await connection.OpenAsync(Ct);
        await using var tx = await connection.BeginTransactionAsync(Ct);
        await using (var scoped = new NpgsqlCommand($"select set_config('levee.scope', '{scope}', true), set_config('levee.platform', '{(platform ? "on" : "off")}', true)", connection, tx))
        {
            await scoped.ExecuteNonQueryAsync(Ct);
        }
        await using var count = new NpgsqlCommand(sql, connection, tx);
        return Convert.ToInt64(await count.ExecuteScalarAsync(Ct), System.Globalization.CultureInfo.InvariantCulture);
    }

    [Fact]
    public async Task A_login_not_levees_granted_an_isolated_table_reads_none_of_its_rows_whatever_scope_it_sets()
    {
        var tenant = $"t{Guid.CreateVersion7():N}";
        await SeedAsync(tenant);
        var (role, reader) = await ReaderAsync("notes");

        var everyScope = await Assert.ThrowsAsync<PostgresException>(() => CountAsync(reader, "select count(*) from notes", tenant, platform: true));
        var itsScope = await Assert.ThrowsAsync<PostgresException>(() => CountAsync(reader, "select count(*) from notes", tenant, platform: false));

        Assert.Equal((PostgresErrorCodes.InsufficientPrivilege, PostgresErrorCodes.InsufficientPrivilege), (everyScope.SqlState, itsScope.SqlState));
        Assert.Equal("false false", await postgres.TextAsync(
            $"select has_function_privilege('{role}', 'public.levee_scope()', 'execute') || ' ' || has_function_privilege('{role}', 'public.levee_platform()', 'execute')"));
    }

    [Fact]
    public async Task A_login_not_levees_granted_a_shared_table_reads_its_rows()
    {
        var table = $"shared_{Guid.CreateVersion7():N}"[..24];
        await postgres.ExecuteAsync($"""
            create table {table} (id uuid primary key, name text not null);
            {LeveeSchema.Shared(table)}
            begin;
            select set_config('levee.platform', 'on', true);
            insert into {table} values (gen_random_uuid(), 'basic'), (gen_random_uuid(), 'pro');
            commit;
            """);
        var (_, reader) = await ReaderAsync(table);

        Assert.Equal(2, await CountAsync(reader, $"select count(*) from {table}", "", platform: false));
    }

    /// <summary>
    /// The runtime role through its policies (the billed sends' and the once markers' read the scope through
    /// <c>levee_parent_level</c>, and their writers' through <c>levee_billed_send_scope</c>), the drain by its own policy on the
    /// audit, the jobs role by its own on the queue, the owner by owning the functions.
    /// </summary>
    [Fact]
    public async Task Levees_own_roles_read_as_they_did()
    {
        var tenant = $"t{Guid.CreateVersion7():N}";
        await SeedAsync(tenant);
        var audited = Guid.CreateVersion7();
        await postgres.ExecuteAsync($"insert into levee_audit (id, at, scope, subject, operation, input) values ('{audited}', now(), '{tenant}', 'ada', 'notes.create', '{{}}')");
        var queued = await postgres.CountAsync("insert into oxbow_job (kind, args) values ('probe.seeded', '{}') returning id");

        Assert.Equal(1, await CountAsync(postgres.App, "select count(*) from notes", tenant, platform: false));
        Assert.Equal(1, await CountAsync(postgres.App, $"select (levee_billed_send_scope() = '{tenant}')::int", tenant, platform: false));
        Assert.Equal(0, await CountAsync(postgres.App, "select count(*) from levee_billed_send", tenant, platform: false));
        Assert.Equal(0, await CountAsync(postgres.App, "select count(*) from levee_once", tenant, platform: false));
        Assert.Equal(1, await CountAsync(postgres.App, "select count(*) from levee_audit", tenant, platform: false));
        Assert.Equal(1, await CountAsync(postgres.Drain, $"select count(*) from levee_audit where id = '{audited}'", "", platform: false));
        Assert.True(await CountAsync(postgres.Drain, "select count(*) from levee_audit_aggregate", "", platform: false) >= 0);
        Assert.Equal(1, await CountAsync(postgres.Jobs, $"select count(*) from oxbow_job where id = {queued}", "", platform: false));
        Assert.Equal(2, await CountAsync(postgres.Owner, $"select count(*) from notes where tenant like '%{tenant}'", "", platform: true));
    }

    /// <summary>
    /// A grant of PUBLIC's another role made, which the owner's revoke can't take back: neither the owner's upgrade nor Levee's
    /// grants finish while it's there.
    /// </summary>
    [Theory]
    [InlineData("upgrade")]
    [InlineData("grants")]
    public async Task Levees_upgrade_and_grants_refuse_while_public_may_still_run_the_scope_functions(string by)
    {
        var grantor = $"grantor_{Guid.CreateVersion7():N}"[..30];
        await postgres.ExecuteAsync($"""
            create role {grantor} nosuperuser nobypassrls;
            grant usage on schema public to {grantor};
            grant execute on function public.levee_platform() to {grantor} with grant option;
            set role {grantor};
            grant execute on function public.levee_platform() to public;
            reset role;
            """);
        try
        {
            var refused = await Assert.ThrowsAsync<PostgresException>(() => postgres.ExecuteAsync(by == "upgrade" ? LeveeSchema.Upgrade() : PostgresFixture.Grants));

            Assert.Contains("PUBLIC may still run public.levee_scope() or public.levee_platform()", refused.MessageText, StringComparison.Ordinal);
            Assert.StartsWith("Fix: as the role that granted it", refused.Hint, StringComparison.Ordinal);
        }
        finally
        {
            await postgres.ExecuteAsync($"""
                revoke execute on function public.levee_platform() from {grantor} cascade;
                {PostgresFixture.Grants}
                """);
        }
    }
}
