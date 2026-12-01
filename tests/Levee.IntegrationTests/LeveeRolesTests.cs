using Levee.EntityFrameworkCore;
using Npgsql;

namespace Levee.IntegrationTests;

/// <summary>The app's login roles as Levee makes them, held to what its grants accept.</summary>
public sealed class LeveeRolesTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Levees_roles_are_made_once_held_to_what_its_grants_accept_and_never_the_owner()
    {
        var (fresh, raised) = ($"r{Guid.CreateVersion7():N}"[..20], $"r{Guid.CreateVersion7():N}"[..20]);
        await postgres.ExecuteAsync($"create role {raised} login createdb createrole bypassrls");

        await postgres.ExecuteAsync(LeveeSchema.Roles(fresh, raised));
        await postgres.ExecuteAsync(LeveeSchema.Roles(fresh, raised));

        foreach (var role in new[] { fresh, raised })
        {
            Assert.Equal("t|f|f|f|f|f", await postgres.TextAsync(
                "select concat_ws('|', rolcanlogin, rolsuper, rolbypassrls, rolcreaterole, rolcreatedb, rolreplication) from pg_roles where rolname = $1", role));
        }
        Assert.Equal("False", await postgres.TextAsync("select has_schema_privilege('public', 'public', 'create')"));
        Assert.Equal("False", await postgres.TextAsync("select has_schema_privilege('public', 'public', 'usage')"));
        Assert.Equal("False", await postgres.TextAsync("select has_database_privilege('public', current_database(), 'temporary')"));
        var owner = await postgres.TextAsync("select current_user");
        var refused = await Assert.ThrowsAsync<PostgresException>(() => postgres.ExecuteAsync(LeveeSchema.Roles(owner)));
        Assert.Contains("is the owner", refused.MessageText, StringComparison.Ordinal);
        Assert.Equal("True", await postgres.TextAsync("select rolsuper from pg_roles where rolname = current_user"));
        // Levee's grants accept what Roles made: run and rolled back, so the fixture's runtime role stays the one registered.
        await using var connection = new NpgsqlConnection(postgres.Owner);
        await connection.OpenAsync(Ct);
        await using var tx = await connection.BeginTransactionAsync(Ct);
        await using (var grants = new NpgsqlCommand(LeveeSchema.Grants(fresh), connection, tx))
        {
            await grants.ExecuteNonQueryAsync(Ct);
        }
        await tx.RollbackAsync(Ct);
    }

    [Fact]
    public async Task What_PUBLIC_reaches_is_checked_after_oxbows_grants_give_the_runtime_role_public()
    {
        var database = $"public_{Guid.CreateVersion7():N}"[..30];
        var (app, jobs) = ($"a{database}"[..30], $"j{database}"[..30]);
        await postgres.ExecuteAsync($"create database {database};");
        var owner = new NpgsqlConnectionStringBuilder(postgres.Owner) { Database = database }.ConnectionString;
        try
        {
            // Levee in a schema of its own, Oxbow in public: only Oxbow's grants give the runtime role public.
            await OwnerSetup.ExecuteAsync(owner, $"""
                {LeveeSchema.Roles(app, jobs)}
                {OwnerSetup.LeveeSchema("billing")}
                {OwnerSetup.JobsSchema()}
                create function public.open_definer() returns int language sql security definer as 'select 1';
                """, Ct);

            var refused = await Assert.ThrowsAsync<PostgresException>(() => OwnerSetup.ExecuteAsync(owner, OwnerSetup.Grants("billing", app, jobs), Ct));

            Assert.Contains("open_definer() (security definer)", refused.MessageText, StringComparison.Ordinal);
            Assert.Equal("False", await ScalarAsync(owner, $"select has_schema_privilege('{app}', 'public', 'usage')"));
        }
        finally
        {
            NpgsqlConnection.ClearAllPools();
            await postgres.ExecuteAsync($"drop database {database} with (force); drop role {app}; drop role {jobs};");
        }
    }

    private static async Task<string?> ScalarAsync(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        return (await command.ExecuteScalarAsync(Ct))?.ToString();
    }
}
