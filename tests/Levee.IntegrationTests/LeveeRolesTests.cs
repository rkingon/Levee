using Levee.EntityFrameworkCore;
using Npgsql;

namespace Levee.IntegrationTests;

/// <summary>The app's login roles as Levee makes them, held to what its grants accept.</summary>
public sealed class LeveeRolesTests(OwnPostgresFixture postgres) : IClassFixture<OwnPostgresFixture>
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
    public async Task The_owners_state_names_the_roles_the_database_is_granted_to_and_whether_the_app_still_enqueues()
    {
        var database = $"granted_{Guid.CreateVersion7():N}"[..30];
        var (app, jobs) = ($"a{database}"[..30], $"j{database}"[..30]);
        await postgres.ExecuteAsync($"create database {database};");
        var owner = new NpgsqlConnectionStringBuilder(postgres.Owner) { Database = database }.ConnectionString;
        try
        {
            await OwnerSetup.ExecuteAsync(owner, $"{OwnerSetup.Roles(app, jobs)}\n{OwnerSetup.LeveeSchema("public")}\n{OwnerSetup.JobsSchema()}", Ct);
            var made = await OwnerSetup.StateAsync(owner, "public", Ct);

            await OwnerSetup.ExecuteAsync(owner, OwnerSetup.Grants("public", app, jobs), Ct);
            var granted = await OwnerSetup.StateAsync(owner, "public", Ct);
            // Levee's grants alone reset the app's role, Oxbow's with them; the jobs role's policy stays.
            await OwnerSetup.ExecuteAsync(owner, LeveeSchema.Grants(app), Ct);
            var reset = await OwnerSetup.StateAsync(owner, "public", Ct);

            Assert.Equal((null, null, false), (made.Runtime, made.Worker, made.Enqueues));
            Assert.Equal((app, jobs, true), (granted.Runtime, granted.Worker, granted.Enqueues));
            Assert.Equal((app, jobs, false), (reset.Runtime, reset.Worker, reset.Enqueues));
        }
        finally
        {
            NpgsqlConnection.ClearAllPools();
            await postgres.ExecuteAsync($"drop database {database} with (force); drop role {app}; drop role {jobs};");
        }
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
            Assert.Contains($"granted by {owner}, and Postgres takes a grant back only as the role that made it, which {master} neither is nor can set role to",
                refused.MessageText, StringComparison.Ordinal);
            Assert.Equal($"Fix: grant {owner} to {master} with inherit false, set true (the role that made each may), or revoke it as {owner}.", refused.Hint);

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

    [Fact]
    public async Task A_schema_owner_can_bootstrap_beside_an_independently_owned_store()
    {
        // As production has it: Levee's roles made first, PUBLIC holding nothing on public, so the schema's owner holds none there.
        await postgres.ExecuteAsync(LeveeSchema.Roles($"r{Guid.CreateVersion7():N}"[..20]));
        await postgres.ExecuteAsync("create role review_owner login password 'review'; create role review_runtime; " +
            "create schema review_product authorization review_owner; create schema review_directory;");
        var login = new NpgsqlConnectionStringBuilder(postgres.App) { Username = "review_owner", Password = "review" };
        await using var owner = NpgsqlDataSource.Create(login.ConnectionString);
        await using var install = owner.CreateCommand(LeveeSchema.Create("review_product"));
        await install.ExecuteNonQueryAsync(Ct);
        await using var grant = owner.CreateCommand(LeveeSchema.Grants("review_runtime", "review_product"));
        await grant.ExecuteNonQueryAsync(Ct);
    }

    /// <summary>A database as RDS has one: its master, which owns it and made its owner, which owns public, and a deputy the master made.</summary>
    private sealed record Rds(string Master, string Owner, string Deputy, string App, string Jobs, string Database, string AsMaster, string Superuser);

    private async Task<Rds> RdsAsync()
    {
        var suffix = $"{Guid.CreateVersion7():N}"[..12];
        var (master, database) = ($"master_{suffix}", $"rds_{suffix}");
        await postgres.ExecuteAsync($"create role {master} login password 'master' createrole createdb;");
        var asMaster = new NpgsqlConnectionStringBuilder(postgres.Owner) { Username = master, Password = "master" }.ConnectionString;
        await OwnerSetup.ExecuteAsync(asMaster, $"create database {database}", Ct);
        var rds = new Rds(master, $"owner_{suffix}", $"deputy_{suffix}", $"app_{suffix}", $"jobs_{suffix}", database,
            new NpgsqlConnectionStringBuilder(asMaster) { Database = database }.ConnectionString,
            new NpgsqlConnectionStringBuilder(postgres.Owner) { Database = database }.ConnectionString);
        await OwnerSetup.ExecuteAsync(rds.AsMaster, $"""
            create role {rds.Owner} login;
            create role {rds.Deputy} createrole;
            grant {rds.Owner} to {master} with inherit false, set true;
            grant {rds.Deputy} to {master} with inherit false, set true;
            """, Ct);
        await OwnerSetup.ExecuteAsync(rds.Superuser, $"alter schema public owner to {rds.Owner}", Ct);
        return rds;
    }

    private async Task DropAsync(Rds rds)
    {
        NpgsqlConnection.ClearAllPools();
        await postgres.ExecuteAsync($"""
            drop database {rds.Database} with (force);
            drop role if exists {rds.App}; drop role if exists {rds.Jobs}; drop role {rds.Deputy}; drop role {rds.Owner}; drop role {rds.Master};
            """);
    }

    private static Task<string?> PublicHoldsAsync(Rds rds) => ScalarAsync(rds.Superuser, """
        select coalesce(string_agg(a.privilege_type || ' by ' || pg_get_userbyid(a.grantor), ', ' order by pg_get_userbyid(a.grantor)::text), '')
        from pg_namespace n, aclexplode(coalesce(n.nspacl, acldefault('n', n.nspowner))) a where n.nspname = 'public' and a.grantee = 0
        """);

    [Fact]
    public async Task PUBLICs_grants_by_roles_besides_the_owner_are_each_revoked_as_the_role_that_made_them()
    {
        var rds = await RdsAsync();
        try
        {
            // The owner's own grant to PUBLIC, the master's (by the grant option the owner gave it), and the deputy's.
            await OwnerSetup.ExecuteAsync(rds.Superuser, $"""
                set role {rds.Owner};
                grant usage on schema public to {rds.Master}, {rds.Deputy} with grant option;
                grant usage on schema public to public;
                set role {rds.Master};
                grant usage on schema public to public;
                set role {rds.Deputy};
                grant usage on schema public to public;
                """, Ct);
            await OwnerSetup.ExecuteAsync(rds.AsMaster, $"revoke {rds.Deputy} from {rds.Master}", Ct);
            Assert.Equal($"USAGE by {rds.Deputy}, USAGE by {rds.Master}, USAGE by {rds.Owner}", await PublicHoldsAsync(rds));

            // The deputy's is one the master can't take back: refused, naming it, and nothing changed.
            var refused = await Assert.ThrowsAsync<PostgresException>(() => OwnerSetup.ExecuteAsync(rds.AsMaster, LeveeSchema.Roles(rds.App), Ct));
            Assert.Contains($"PUBLIC still holds create and usage on schema public, granted by {rds.Deputy}", refused.MessageText, StringComparison.Ordinal);
            Assert.StartsWith($"Fix: grant {rds.Deputy} to {rds.Master} with inherit false, set true", refused.Hint, StringComparison.Ordinal);
            Assert.Equal($"USAGE by {rds.Deputy}, USAGE by {rds.Master}, USAGE by {rds.Owner}", await PublicHoldsAsync(rds));

            await OwnerSetup.ExecuteAsync(rds.AsMaster, $"grant {rds.Deputy} to {rds.Master} with inherit false, set true", Ct);
            await OwnerSetup.ExecuteAsync(rds.AsMaster, LeveeSchema.Roles(rds.App), Ct);

            Assert.Equal("", await PublicHoldsAsync(rds));
        }
        finally
        {
            await DropAsync(rds);
        }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task The_role_a_revoke_sets_is_the_one_its_caller_had_after_it(bool transaction, bool deputy)
    {
        var rds = await RdsAsync();
        try
        {
            await OwnerSetup.ExecuteAsync(rds.Superuser, $"set role {rds.Owner}; grant usage on schema public to public;", Ct);
            await using var connection = new NpgsqlConnection(rds.AsMaster);
            await connection.OpenAsync(Ct);
            await using var tx = transaction ? await connection.BeginTransactionAsync(Ct) : null;
            async Task<string?> RunAsync(string sql)
            {
                await using var command = new NpgsqlCommand(sql, connection, tx);
                return (await command.ExecuteScalarAsync(Ct))?.ToString();
            }
            if (deputy)
            {
                await RunAsync($"set {(transaction ? "local " : "")}role {rds.Deputy}");
            }

            await RunAsync(LeveeSchema.Roles(rds.App));

            var expected = deputy ? rds.Deputy : rds.Master;
            Assert.Equal($"{expected}|{(deputy ? rds.Deputy : "none")}", await RunAsync("select current_user || '|' || current_setting('role')"));
            if (tx is not null)
            {
                await tx.CommitAsync(Ct);
            }
            Assert.Equal("", await PublicHoldsAsync(rds));
        }
        finally
        {
            await DropAsync(rds);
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
