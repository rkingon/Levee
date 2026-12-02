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

    [Fact]
    public async Task A_managed_databases_master_makes_the_roles_and_revokes_PUBLICs_defaults_as_the_owner_of_public()
    {
        // As RDS has it: a master that makes roles and databases, no superuser, owning the database but not public.
        var suffix = $"{Guid.CreateVersion7():N}"[..12];
        var (master, owner, app, jobs, database) = ($"master_{suffix}", $"owner_{suffix}", $"app_{suffix}", $"jobs_{suffix}", $"rds_{suffix}");
        await postgres.ExecuteAsync($"create role {master} login password 'master' createrole createdb;");
        var asMaster = new NpgsqlConnectionStringBuilder(postgres.Owner) { Username = master, Password = "master" }.ConnectionString;
        await OwnerSetup.ExecuteAsync(asMaster, $"create database {database}", Ct);
        asMaster = new NpgsqlConnectionStringBuilder(asMaster) { Database = database }.ConnectionString;
        var superuser = new NpgsqlConnectionStringBuilder(postgres.Owner) { Database = database }.ConnectionString;
        try
        {
            await OwnerSetup.ExecuteAsync(asMaster, $"create role {owner} login", Ct);
            await OwnerSetup.ExecuteAsync(superuser, $"alter schema public owner to {owner}; set role {owner}; revoke all on schema public from public;", Ct);

            // Where PUBLIC already holds nothing on public, the master, holding nothing there either, has nothing to revoke.
            await OwnerSetup.ExecuteAsync(asMaster, LeveeSchema.Roles(app, jobs), Ct);

            await OwnerSetup.ExecuteAsync(superuser, $"set role {owner}; grant usage on schema public to public;", Ct);
            var refused = await Assert.ThrowsAsync<PostgresException>(() => OwnerSetup.ExecuteAsync(asMaster, LeveeSchema.Roles(app, jobs), Ct));
            Assert.Contains($"as its owner, {owner}, and {master} is neither it nor can set role to it", refused.MessageText, StringComparison.Ordinal);
            Assert.Equal($"Fix: grant {owner} to {master} with inherit false, set true (the role that made {owner} may), or run LeveeSchema.Roles as {owner}.", refused.Hint);

            // The master made the owner, so it may grant itself the owner to set role to, holding none of its privileges outside it.
            await OwnerSetup.ExecuteAsync(asMaster, $"grant {owner} to {master} with inherit false, set true;", Ct);
            Assert.Equal(master, await ScalarAsync(asMaster, $"{LeveeSchema.Roles(app, jobs)} select current_user"));
            await OwnerSetup.ExecuteAsync(asMaster, LeveeSchema.Roles(app, jobs), Ct);

            Assert.Equal("False", await ScalarAsync(superuser, "select has_schema_privilege('public', 'public', 'usage')"));
            Assert.Equal("False", await ScalarAsync(superuser, "select has_schema_privilege('public', 'public', 'create')"));
            Assert.Equal("False", await ScalarAsync(superuser, "select has_database_privilege('public', current_database(), 'temporary')"));
            Assert.Equal("t|f|f|f|f|f", await ScalarAsync(superuser,
                $"select concat_ws('|', rolcanlogin, rolsuper, rolbypassrls, rolcreaterole, rolcreatedb, rolreplication) from pg_roles where rolname = '{app}'"));
            var owned = await Assert.ThrowsAsync<PostgresException>(() => OwnerSetup.ExecuteAsync(asMaster, LeveeSchema.Roles(owner), Ct));
            Assert.Contains($"{owner} is the owner", owned.MessageText, StringComparison.Ordinal);
        }
        finally
        {
            NpgsqlConnection.ClearAllPools();
            await postgres.ExecuteAsync($"drop database {database} with (force); drop role if exists {app}; drop role if exists {jobs}; drop role {owner}; drop role {master};");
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
