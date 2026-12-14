using Levee.EntityFrameworkCore;
using Levee.Generated;
using Npgsql;

namespace Levee.IntegrationTests;

/// <summary>
/// A role reused from an earlier setup, granted again: the runtime role (<c>Grants</c>) and a drain's (<c>DrainGrants</c>) are
/// each reset to exactly their list, on every kind of object Postgres keeps privileges on, and what no revoke takes back is
/// refused with its fix. Each case is checked as the role itself. A fixture of its own: some cases change what PUBLIC holds,
/// for the whole database, until they put it back.
/// </summary>
public sealed class RoleResetTests(OwnPostgresFixture postgres) : IClassFixture<OwnPostgresFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public enum Kind
    {
        Runtime,
        Drain,
    }

    /// <summary>A role of its own, and what grants it: the drain's on this installation, or the runtime role's on one of its own.</summary>
    private async Task<(string Role, string Grant)> FreshAsync(Kind kind)
    {
        var role = $"r{Guid.CreateVersion7():N}"[..24];
        await postgres.ExecuteAsync($"create role {role} login password 'reset' nosuperuser nobypassrls nocreaterole nocreatedb;");
        if (kind == Kind.Drain)
        {
            return (role, LeveeSchema.DrainGrants(role));
        }
        var schema = $"s{role}";
        await postgres.ExecuteAsync($"create schema {schema};\n{LeveeSchema.Create(schema)}");
        return (role, LeveeSchema.Grants(role, schema));
    }

    private string Login(string role) => new NpgsqlConnectionStringBuilder(postgres.Owner) { Username = role, Password = "reset" }.ConnectionString;

    private async Task<string?> AsAsync(string role, string sql)
    {
        await using var connection = new NpgsqlConnection(Login(role));
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        try
        {
            await command.ExecuteNonQueryAsync(Ct);
            return null;
        }
        catch (PostgresException e)
        {
            return e.SqlState;
        }
    }

    /// <summary>What an earlier setup granted the role directly, then what it tried with it: revoked, so refused.</summary>
    public static TheoryData<Kind, string, string, string> Revoked()
    {
        // {s} is a schema the role is granted usage on, so only the reset can stand between it and what's there.
        var cases = new (string Name, string Setup, string Probe)[]
        {
            ("a function that runs as its owner", "create table {s}.{u}_secret(v text); create function {s}.{u}_leak() returns text language sql security definer "
                + "as 'select v from {s}.{u}_secret'; revoke all on function {s}.{u}_leak() from public; grant execute on function {s}.{u}_leak() to {r};",
                "select {s}.{u}_leak()"),
            ("create on a schema", "grant usage, create on schema {s} to {r};", "create table {s}.{u}_mine(v int)"),
            ("create on the database", "do $$ begin execute format('grant create on database %I to {r}', current_database()); end $$;", "create schema {u}_mine"),
            ("a sequence", "create sequence {s}.{u}_seq; grant all on sequence {s}.{u}_seq to {r};", "select nextval('{s}.{u}_seq')"),
            ("a column", "create table {s}.{u}_secret(v text); grant select(v) on {s}.{u}_secret to {r};", "select v from {s}.{u}_secret"),
            ("a grant option", "create table {s}.{u}_secret(v text); grant select on {s}.{u}_secret to {r} with grant option;", "select v from {s}.{u}_secret"),
            ("a large object", "select lo_from_bytea({n}, convert_to('private', 'UTF8')); grant select on large object {n} to {r};", "select lo_get({n})"),
        };
        var data = new TheoryData<Kind, string, string, string>();
        foreach (var kind in Enum.GetValues<Kind>())
        {
            foreach (var (name, setup, probe) in cases)
            {
                data.Add(kind, name, setup, probe);
            }
        }
        // The runtime role is granted the writer on purpose: a drain never is.
        data.Add(Kind.Drain, "Levee's audit writer", "grant execute on function public.levee_audit_write(uuid, text, text, text, jsonb) to {r};",
            "select public.levee_audit_write(gen_random_uuid(), null, 'forged', 'forged.op', '{}')");
        return data;
    }

    [Theory]
    [MemberData(nameof(Revoked))]
    public async Task What_was_granted_before_is_revoked(Kind kind, string name, string setup, string probe)
    {
        _ = name;
        var (role, grant) = await FreshAsync(kind);
        var unique = role[^10..];
        var lo = Random.Shared.Next(100_000, 900_000);
        var schema = kind == Kind.Drain ? "public" : $"s{role}";
        string Fill(string sql) => sql.Replace("{r}", role, StringComparison.Ordinal).Replace("{u}", $"x{unique}", StringComparison.Ordinal)
            .Replace("{s}", schema, StringComparison.Ordinal).Replace("{n}", lo.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);
        await postgres.ExecuteAsync(Fill(setup));
        try
        {
            await postgres.ExecuteAsync(grant);

            Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, await AsAsync(role, Fill(probe)));
        }
        finally
        {
            await postgres.ExecuteAsync($"select lo_unlink(oid) from pg_largeobject_metadata where oid = {lo}; drop owned by {role}; drop role {role};");
        }
    }

    /// <summary>What no revoke of the owner's takes back: refused, named, with its fix; and what it gave, never given.</summary>
    public static TheoryData<Kind, string, string, string, string> Refused()
    {
        var cases = new (string Name, string Setup, string Undo, string Named)[]
        {
            ("a table it owns", "create table {u}_mine(v int); alter table {u}_mine owner to {r};", "", "{u}_mine"),
            ("a schema it owns", "create schema {u}_mine authorization {r};", "", "{u}_mine"),
            ("a sequence it owns", "create sequence {u}_seq; alter sequence {u}_seq owner to {r};", "", "{u}_seq"),
            ("a function it owns", "create function {u}_owned() returns int language sql as 'select 1'; alter function {u}_owned() owner to {r};", "",
                "{u}_owned()"),
            ("a table PUBLIC reads", "create table {u}_open(v int); grant select on {u}_open to public;", "drop table {u}_open;", "{u}_open"),
            ("a sequence PUBLIC uses", "create sequence {u}_seq; grant usage on sequence {u}_seq to public;", "drop sequence {u}_seq;", "{u}_seq"),
            ("a schema PUBLIC creates in", "create schema {u}_open; grant create on schema {u}_open to public;", "drop schema {u}_open;", "schema {u}_open (create)"),
            ("a large object PUBLIC reads", "select lo_from_bytea({n}, convert_to('private', 'UTF8')); grant select on large object {n} to public;",
                "select lo_unlink({n});", "large object {n}"),
            ("a function that runs as its owner, which PUBLIC may call", "create function {u}_open() returns int language sql security definer as 'select 1';",
                "drop function {u}_open();", "function {u}_open() (security definer)"),
            // Granted on by a role holding a grant option, not by the owner, whose revoke takes back only its own grants.
            ("a grant another role made", "create role {u}_grantor; create table {u}_theirs(v int); grant select on {u}_theirs to {u}_grantor with grant option; "
                + "set role {u}_grantor; grant select on {u}_theirs to {r}; reset role;", "drop table {u}_theirs cascade; drop role {u}_grantor;", "{u}_theirs"),
            // A function that runs as its owner, granted on by a role holding the grant option: no table names it, and PUBLIC can't call it.
            ("a function another role granted it", "create role {u}_grantor; create function {u}_fn() returns int language sql security definer as 'select 1'; "
                + "revoke all on function {u}_fn() from public; grant execute on function {u}_fn() to {u}_grantor with grant option; "
                + "set role {u}_grantor; grant execute on function {u}_fn() to {r}; reset role;", "drop function {u}_fn() cascade; drop role {u}_grantor;", "{u}_fn()"),
            ("a role it belongs to", "create role {u}_lender; grant {u}_lender to {r};", "drop role {u}_lender;", "belongs to {u}_lender"),
            ("making databases", "alter role {r} createdb;", "", "is createdb"),
            ("streaming the cluster", "alter role {r} replication;", "", "is replication"),
        };
        var data = new TheoryData<Kind, string, string, string, string>();
        foreach (var kind in Enum.GetValues<Kind>())
        {
            foreach (var (name, setup, undo, named) in cases)
            {
                data.Add(kind, name, setup, undo, named);
            }
        }
        return data;
    }

    [Theory]
    [MemberData(nameof(Refused))]
    public async Task What_no_revoke_takes_back_is_refused_with_its_fix(Kind kind, string name, string setup, string undo, string named)
    {
        _ = name;
        var (role, grant) = await FreshAsync(kind);
        var unique = $"x{role[^10..]}";
        var lo = Random.Shared.Next(100_000, 900_000);
        string Fill(string sql) => sql.Replace("{r}", role, StringComparison.Ordinal).Replace("{u}", unique, StringComparison.Ordinal)
            .Replace("{n}", lo.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);
        await postgres.ExecuteAsync(Fill(setup));
        try
        {
            var refused = await Assert.ThrowsAsync<PostgresException>(() => postgres.ExecuteAsync(grant));

            Assert.Contains(Fill(named), refused.MessageText, StringComparison.Ordinal);
            Assert.StartsWith("Fix: ", refused.Hint, StringComparison.Ordinal);
            // Refused whole: nothing of its list was granted on the way.
            Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, await AsAsync(role, kind == Kind.Drain ? "select 1 from public.levee_event_cursor"
                : $"select 1 from s{role}.levee_audit"));
        }
        finally
        {
            await postgres.ExecuteAsync(Fill($"{undo} reassign owned by {{r}} to current_user; drop owned by {{r}}; drop role {{r}};"));
        }
    }

    [Theory]
    [InlineData(Kind.Runtime)]
    [InlineData(Kind.Drain)]
    public async Task A_function_that_runs_as_its_owner_in_a_schema_the_role_cant_use_doesnt_block_it(Kind kind)
    {
        var (role, grant) = await FreshAsync(kind);
        var hidden = $"h{role}";
        // PUBLIC's default EXECUTE, but no USAGE on its schema: calling it is denied by the schema.
        await postgres.ExecuteAsync($"create schema {hidden}; create function {hidden}.secret() returns int language sql security definer as 'select 1';");
        try
        {
            await postgres.ExecuteAsync(grant);

            Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, await AsAsync(role, $"select {hidden}.secret()"));
        }
        finally
        {
            await postgres.ExecuteAsync($"drop schema {hidden} cascade;");
        }
    }

    [Theory]
    [InlineData(Kind.Runtime)]
    [InlineData(Kind.Drain)]
    public async Task A_late_refusal_leaves_the_role_as_its_last_grant_left_it(Kind kind)
    {
        var (role, grant) = await FreshAsync(kind);
        var schema = kind == Kind.Drain ? "public" : $"s{role}";
        await postgres.ExecuteAsync(grant);
        var reads = kind == Kind.Drain ? "select 1 from public.levee_event_cursor" : $"select 1 from {schema}.levee_audit";
        Assert.Null(await AsAsync(role, reads));
        // Refused by the last check, after the reset has revoked and the grants have been made again.
        var open = $"{schema}.x{role[^10..]}_open";
        await postgres.ExecuteAsync($"create function {open}() returns int language sql security definer as 'select 1';");
        try
        {
            var refused = await Assert.ThrowsAsync<PostgresException>(() => postgres.ExecuteAsync(grant));
            Assert.Contains("(security definer)", refused.MessageText, StringComparison.Ordinal);

            Assert.Null(await AsAsync(role, reads));
            await using var owner = new NpgsqlConnection(postgres.Owner);
            await owner.OpenAsync(Ct);
            await using var state = new NpgsqlCommand(kind == Kind.Drain
                ? $"select count(*)::text from pg_policy where polname = 'levee_drain_{role}'"
                : $"select {schema}.levee_runtime()::text", owner);
            Assert.Equal(kind == Kind.Drain ? "2" : role, await state.ExecuteScalarAsync(Ct));
        }
        finally
        {
            await postgres.ExecuteAsync($"drop function {open}();");
        }
    }

    [Fact]
    public async Task A_fresh_database_with_postgres_defaults_takes_both_roles_grants()
    {
        var database = $"fresh_{Guid.CreateVersion7():N}"[..30];
        var (runtime, drain) = ($"rt{database}"[..30], $"dr{database}"[..30]);
        await postgres.ExecuteAsync($"""
            create database {database};
            create role {runtime} login password 'reset' nosuperuser nobypassrls nocreaterole nocreatedb;
            create role {drain} login password 'reset' nosuperuser nobypassrls nocreaterole nocreatedb;
            """);
        var fresh = new NpgsqlConnectionStringBuilder(postgres.Owner) { Database = database };
        try
        {
            // Nothing of PUBLIC's defaults revoked first: connect and temporary on the database, usage on public, execute on functions.
            await using (var connection = new NpgsqlConnection(fresh.ConnectionString))
            {
                await connection.OpenAsync(Ct);
                await using var setup = new NpgsqlCommand($"{LeveeSchema.Sql}\n{LeveeSchema.Modules(LeveeComposition.Modules)}\n{LeveeSchema.Grants(runtime)}\n{LeveeSchema.DrainGrants(drain)}", connection);
                await setup.ExecuteNonQueryAsync(Ct);
            }

            foreach (var (role, sql) in new[] { (runtime, "select 1 from levee_audit"), (drain, "select 1 from levee_event_cursor") })
            {
                await using var connection = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(fresh.ConnectionString) { Username = role, Password = "reset" }.ConnectionString);
                await connection.OpenAsync(Ct);
                await using var probe = new NpgsqlCommand(sql, connection);
                await probe.ExecuteNonQueryAsync(Ct);
            }
        }
        finally
        {
            NpgsqlConnection.ClearAllPools();
            await postgres.ExecuteAsync($"drop database {database} with (force); drop role {runtime}; drop role {drain};");
        }
    }

    [Fact]
    public async Task What_it_owns_is_refused_with_how_to_give_it_away()
    {
        var (role, grant) = await FreshAsync(Kind.Drain);
        await postgres.ExecuteAsync($"create table x{role}_mine(v int); alter table x{role}_mine owner to {role};");

        var refused = await Assert.ThrowsAsync<PostgresException>(() => postgres.ExecuteAsync(grant));

        Assert.Contains($"reassign owned by {role} to <owner>", refused.Hint, StringComparison.Ordinal);
        Assert.DoesNotContain("revoke", refused.Hint, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task A_drain_role_reused_for_another_installation_reaches_only_that_ones()
    {
        var (role, grant) = await FreshAsync(Kind.Drain);
        await postgres.ExecuteAsync(grant);
        Assert.Null(await AsAsync(role, "select 1 from public.levee_audit"));
        var other = $"o{role}";
        await postgres.ExecuteAsync($"create schema {other};\n{LeveeSchema.Create(other)}\n{LeveeSchema.Modules(LeveeComposition.Modules, other)}");

        await postgres.ExecuteAsync(LeveeSchema.DrainGrants(role, other));

        Assert.Null(await AsAsync(role, $"select 1 from {other}.levee_audit"));
        Assert.Null(await AsAsync(role, $"update {other}.levee_event_cursor set id = id"));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, await AsAsync(role, "select 1 from public.levee_audit"));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, await AsAsync(role, "select 1 from public.levee_event_cursor"));
    }

    [Fact]
    public async Task Only_the_worker_policy_on_oxbows_own_table_makes_a_role_the_jobs_role()
    {
        var (role, grant) = await FreshAsync(Kind.Drain);
        // A policy of the same name on a table of the app's own isn't Oxbow's worker policy.
        await postgres.ExecuteAsync($"create table x{role}_jobs(v int); create policy levee_oxbow_worker on x{role}_jobs to {role} using (true);");

        await postgres.ExecuteAsync(grant);
        await postgres.ExecuteAsync($"drop table x{role}_jobs;");

        var jobs = await Assert.ThrowsAsync<PostgresException>(() => postgres.ExecuteAsync(LeveeSchema.DrainGrants("jobs")));
        Assert.Contains("jobs is the jobs role", jobs.MessageText, StringComparison.Ordinal);
        Assert.StartsWith("Fix: ", jobs.Hint, StringComparison.Ordinal);
        var runtime = await Assert.ThrowsAsync<PostgresException>(() => postgres.ExecuteAsync(LeveeSchema.DrainGrants("app")));
        Assert.Contains("app is the app's runtime role", runtime.MessageText, StringComparison.Ordinal);
        Assert.StartsWith("Fix: ", runtime.Hint, StringComparison.Ordinal);
    }

    private NpgsqlDataSource LoginWithAuditPassword(string role) => NpgsqlDataSource.Create(
        new NpgsqlConnectionStringBuilder(postgres.App) { Username = role, Password = "audit" }.ConnectionString);

    [Theory]
    [InlineData("review_lower", "review_lower_schema", "review_lower_app")]
    [InlineData("Review Owner", "review_mixed_schema", "review_mixed_app")]
    public async Task A_migration_owner_can_reconcile_its_own_defaults(string ownerRole, string schema, string runtime)
    {
        await postgres.ExecuteAsync($"create role \"{ownerRole}\" login password 'audit'; create role {runtime}; " +
            $"create schema {schema} authorization \"{ownerRole}\";");
        await using var owner = LoginWithAuditPassword(ownerRole);
        await using var install = owner.CreateCommand(LeveeSchema.Create(schema) +
            $"alter default privileges in schema {schema} grant select on tables to {runtime};");
        await install.ExecuteNonQueryAsync(Ct);
        await using var reset = owner.CreateCommand(LeveeSchema.Grants(runtime, schema));
        await reset.ExecuteNonQueryAsync(Ct);
        await using var remaining = owner.CreateCommand("""
            select count(*) from pg_default_acl a cross join lateral aclexplode(a.defaclacl) g
            where g.grantee = $1::regrole and g.privilege_type = 'SELECT'
            """);
        remaining.Parameters.AddWithValue(runtime);
        Assert.Equal(0L, await remaining.ExecuteScalarAsync(Ct));
    }

    [Fact]
    public async Task An_existing_role_membership_is_accounted_for_by_the_installation_allow_list()
    {
        await postgres.ExecuteAsync("""
            create role review_group_app login password 'audit';
            create role review_catalog_readers;
            grant review_catalog_readers to review_group_app;
            create schema review_catalog;
            create schema review_group_product;
            """ + LeveeSchema.Create("review_catalog") + LeveeSchema.Create("review_group_product") +
            "create table review_catalog.plans(id int);" + LeveeSchema.Shared("review_catalog.plans", "review_catalog") +
            "grant usage on schema review_catalog to review_catalog_readers; grant select on review_catalog.plans to review_catalog_readers;");
        // Refused, naming the role it belongs to: whatever that holds, it holds.
        var refused = await Assert.ThrowsAsync<PostgresException>(() => postgres.ExecuteAsync(LeveeSchema.Grants("review_group_app", "review_group_product")));
        Assert.Contains("belongs to review_catalog_readers", refused.MessageText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_remaining_grant_from_an_independent_owner_is_named_and_setup_can_be_retried()
    {
        await postgres.ExecuteAsync("""
            create role review_installer login password 'audit';
            create role review_supplier login password 'audit';
            create role review_retry_app;
            create schema review_product authorization review_installer;
            create schema review_supplier_data authorization review_supplier;
            """);
        await using var supplier = LoginWithAuditPassword("review_supplier");
        await using var legacy = supplier.CreateCommand("""
            create table review_supplier_data.prices(id int);
            grant select(id) on review_supplier_data.prices to review_retry_app;
            alter default privileges in schema review_supplier_data grant select on tables to review_retry_app;
            """);
        await legacy.ExecuteNonQueryAsync(Ct);
        await using var owner = LoginWithAuditPassword("review_installer");
        await using var install = owner.CreateCommand(LeveeSchema.Create("review_product"));
        await install.ExecuteNonQueryAsync(Ct);
        await using var reset = owner.CreateCommand(LeveeSchema.Grants("review_retry_app", "review_product"));
        var error = await Assert.ThrowsAsync<PostgresException>(() => reset.ExecuteNonQueryAsync(Ct));
        Assert.Contains("review_supplier_data.prices", error.MessageText, StringComparison.Ordinal);
        Assert.Contains("default privileges on new relations belonging to role review_supplier", error.MessageText, StringComparison.Ordinal);
        await using var repair = supplier.CreateCommand("""
            revoke select(id) on review_supplier_data.prices from review_retry_app;
            alter default privileges in schema review_supplier_data revoke select on tables from review_retry_app;
            """);
        await repair.ExecuteNonQueryAsync(Ct);
        await reset.ExecuteNonQueryAsync(Ct);
    }

    [Fact]
    public async Task Reapplying_grants_removes_a_legacy_table_grant_in_a_second_schema()
    {
        await postgres.ExecuteAsync("create schema audit_legacy; create table audit_legacy.lookup(id int);" +
            " grant usage on schema audit_legacy to app; grant select on audit_legacy.lookup to app;" +
            LeveeSchema.Grants("app"));
        await using var app = NpgsqlDataSource.Create(postgres.App);
        // Found by its catalog row: the schema's usage is revoked too, so its name no longer resolves for the role.
        await using var grants = app.CreateCommand("""
            select has_table_privilege(c.oid, 'select') or has_schema_privilege(n.oid, 'usage')
            from pg_class c join pg_namespace n on n.oid = c.relnamespace where n.nspname = 'audit_legacy' and c.relname = 'lookup'
            """);
        Assert.Equal(false, await grants.ExecuteScalarAsync(Ct));
    }

    [Fact]
    public async Task Both_installations_keep_direct_audit_writes_revoked()
    {
        await postgres.ExecuteAsync("create schema audit_billing; create role audit_billing_app login password 'billing';" +
            LeveeSchema.Create("audit_billing") + LeveeSchema.Grants("audit_billing_app", "audit_billing"));
        var billing = new NpgsqlConnectionStringBuilder(postgres.App) { Username = "audit_billing_app", Password = "billing" };
        await using var app = NpgsqlDataSource.Create(billing.ConnectionString);
        await using var grants = app.CreateCommand("""
            select has_table_privilege('audit_billing_app', 'audit_billing.levee_audit', 'insert'),
                   has_table_privilege('audit_billing_app', 'public.levee_audit', 'insert')
            """);
        await using var row = await grants.ExecuteReaderAsync(Ct);
        Assert.True(await row.ReadAsync(Ct));
        Assert.Equal((false, false), (row.GetBoolean(0), row.GetBoolean(1)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Two_installations_keep_their_own_audit_reads_in_either_grant_order(bool reverse)
    {
        var suffix = reverse ? "r" : "f";
        var first = "review_first_" + suffix;
        var second = "review_second_" + suffix;
        foreach (var name in new[] { first, second })
        {
            await postgres.ExecuteAsync($"create schema {name}; create role {name} login password 'audit';" +
                LeveeSchema.Create(name) + $"create table {name}.plans(id int);" + LeveeSchema.Shared($"{name}.plans", name));
        }
        foreach (var name in reverse ? new[] { second, first } : new[] { first, second })
        {
            await postgres.ExecuteAsync(LeveeSchema.Grants(name, name));
        }
        foreach (var (own, other) in new[] { (first, second), (second, first) })
        {
            var login = new NpgsqlConnectionStringBuilder(postgres.App) { Username = own, Password = "audit" };
            await using var app = NpgsqlDataSource.Create(login.ConnectionString);
            await using var query = app.CreateCommand("""
                select s.nspname, c.relname, has_table_privilege(c.oid, 'select'), has_table_privilege(c.oid, 'insert')
                from pg_class c join pg_namespace s on c.relnamespace = s.oid
                where s.nspname in ($1, $2) and c.relname in ('plans','levee_audit')
                """);
            query.Parameters.AddWithValue(own);
            query.Parameters.AddWithValue(other);
            var count = 0;
            await using var rows = await query.ExecuteReaderAsync(Ct);
            while (await rows.ReadAsync(Ct))
            {
                var ours = rows.GetString(0) == own;
                Assert.Equal(ours, rows.GetBoolean(2));
                Assert.Equal(ours && rows.GetString(1) == "plans", rows.GetBoolean(3));
                count++;
            }
            Assert.Equal(4, count);
        }
    }

    [Fact]
    public async Task Reset_reconciles_database_wide_relation_defaults()
    {
        await postgres.ExecuteAsync("create schema review_defaults; create role review_app; " +
            "alter default privileges grant select on tables to review_app;" +
            LeveeSchema.Create("review_defaults") + LeveeSchema.Grants("review_app", "review_defaults"));
        await using var app = NpgsqlDataSource.Create(postgres.App);
        await using var sql = app.CreateCommand("""
            select exists(select from pg_default_acl a cross join lateral aclexplode(a.defaclacl) g
              where g.grantee = 'review_app'::regrole and a.defaclobjtype = 'r'
                and a.defaclnamespace = 0 and g.privilege_type = 'SELECT')
            """);
        Assert.Equal(false, await sql.ExecuteScalarAsync(Ct));
    }
}
