using Levee.EntityFrameworkCore;
using Levee.Generated;
using Levee.Oxbow;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;

namespace Levee.IntegrationTests;

/// <summary>
/// Levee's schema and Oxbow's made where they're already there: <c>dotnet levee dev</c> makes both before the app has a
/// migration, and the app's first migration (<c>AddLeveeSchema</c>, <c>LeveeJobsSchema.Create</c>) makes them again. Either
/// order ends in one catalog, with nothing written before it lost or rewritten.
/// </summary>
public sealed class SchemaAgainTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>The app's first migration as the docs write it: Levee's schema, Oxbow's after it, and a table isolated by tenant.</summary>
    [DbContext(typeof(FirstDb))]
    [Migration("20261130000000_Init")]
    private sealed class Init : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddLeveeSchema();
            migrationBuilder.Sql(LeveeJobsSchema.Create());
            migrationBuilder.CreateTable("notes", table => new
            {
                Id = table.Column<Guid>(type: "uuid"),
                Tenant = table.Column<string>(type: "text"),
                Text = table.Column<string>(type: "text"),
            }, constraints: table => table.PrimaryKey("PK_notes", x => x.Id));
            migrationBuilder.EnableScopeIsolation("notes", "Tenant");
        }
    }

    private sealed class FirstDb(DbContextOptions<FirstDb> options) : DbContext(options);

    /// <summary>A database of its own, as its owner reaches it, and as the app's role.</summary>
    private sealed class Database : IAsyncDisposable
    {
        private readonly Testcontainers.PostgreSql.PostgreSqlContainer _container =
            new Testcontainers.PostgreSql.PostgreSqlBuilder(Environment.GetEnvironmentVariable("LEVEE_POSTGRES_IMAGE") ?? "postgres:17-alpine").Build();

        public string Owner => _container.GetConnectionString();

        public string App => OwnerSetup.As(Owner, "app");

        public static async Task<Database> StartAsync()
        {
            var database = new Database();
            await database._container.StartAsync(Ct);
            await database.RunAsync(OwnerSetup.Roles("app", "jobs"));
            return database;
        }

        public Task RunAsync(string sql) => OwnerSetup.ExecuteAsync(Owner, sql, Ct);

        public async Task<string> TextAsync(string sql)
        {
            await using var connection = new NpgsqlConnection(Owner);
            await connection.OpenAsync(Ct);
            await using var command = new NpgsqlCommand(sql, connection);
            return (await command.ExecuteScalarAsync(Ct))?.ToString() ?? "";
        }

        /// <summary>The app's migrations, as the owner: what <c>dotnet ef database update</c> and a Tool's <c>MigrateAsync</c> run.</summary>
        public async Task MigrateAsync()
        {
            await using var db = new FirstDb(new DbContextOptionsBuilder<FirstDb>().UseNpgsql(Owner)
                // The migration is written by hand, with no model snapshot to compare against.
                .ConfigureWarnings(w => w.Ignore(RelationalEventId.PendingModelChangesWarning)).Options);
            await db.Database.MigrateAsync(Ct);
        }

        /// <summary>A tenant's note and its audit record, written as the app's role, in its scope.</summary>
        public Task WriteAsync(string tenant, string text) => OwnerSetup.ExecuteAsync(App, $"""
            begin;
            select set_config('levee.scope', '{tenant}', true);
            {(text.Length == 0 ? "" : $"insert into notes (\"Id\", \"Tenant\", \"Text\") values ('{Guid.CreateVersion7()}', '{tenant}', '{text}');")}
            select levee_audit_write('{Guid.CreateVersion7()}', '{tenant}', 'ada@{tenant}', 'probe', '{"{}"}'::jsonb);
            commit;
            """, Ct);

        /// <summary>
        /// What the database holds of Levee's, Oxbow's and the app's, as the owner reads the catalog: every relation, column,
        /// index, constraint, trigger, policy, function, type and privilege outside Postgres's own schemas, by name, one per line.
        /// </summary>
        public async Task<string[]> CatalogAsync() => (await TextAsync("""
            with ns as (select oid from pg_namespace where nspname not in ('information_schema') and nspname not like 'pg\_%')
            select string_agg(line, E'\n' order by line) from (
              select format('schema %s owner=%s acl=%s', n.nspname, n.nspowner::regrole, array(select unnest(n.nspacl::text[]) order by 1)) from pg_namespace n join ns on ns.oid = n.oid
              union all
              select format('relation %s kind=%s owner=%s rls=%s forced=%s acl=%s', c.oid::regclass, c.relkind, c.relowner::regrole,
                c.relrowsecurity, c.relforcerowsecurity, array(select unnest(c.relacl::text[]) order by 1))
                from pg_class c join ns on ns.oid = c.relnamespace where c.relkind in ('r', 'p', 'v', 'm', 'f', 'S')
              union all
              select format('column %s.%s %s notnull=%s default=%s acl=%s', c.oid::regclass, a.attname, format_type(a.atttypid, a.atttypmod),
                a.attnotnull, pg_get_expr(d.adbin, d.adrelid), array(select unnest(a.attacl::text[]) order by 1))
                from pg_attribute a join pg_class c on c.oid = a.attrelid join ns on ns.oid = c.relnamespace
                left join pg_attrdef d on d.adrelid = a.attrelid and d.adnum = a.attnum
                where a.attnum > 0 and not a.attisdropped and c.relkind in ('r', 'p', 'v', 'm', 'f')
              union all
              select format('index %s', pg_get_indexdef(i.indexrelid)) from pg_index i join pg_class c on c.oid = i.indrelid join ns on ns.oid = c.relnamespace
              union all
              select format('constraint %s on %s: %s', co.conname, co.conrelid::regclass, pg_get_constraintdef(co.oid))
                from pg_constraint co join ns on ns.oid = co.connamespace where co.conrelid <> 0
              union all
              select format('trigger %s enabled=%s', pg_get_triggerdef(t.oid), t.tgenabled)
                from pg_trigger t join pg_class c on c.oid = t.tgrelid join ns on ns.oid = c.relnamespace where not t.tgisinternal
              union all
              select format('policy %s on %s for %s to %s permissive=%s using (%s) check (%s)', p.polname, p.polrelid::regclass, p.polcmd,
                p.polroles::regrole[], p.polpermissive, pg_get_expr(p.polqual, p.polrelid), pg_get_expr(p.polwithcheck, p.polrelid))
                from pg_policy p join pg_class c on c.oid = p.polrelid join ns on ns.oid = c.relnamespace
              union all
              select format('function %s owner=%s acl=%s definer=%s config=%s volatility=%s body=%s', p.oid::regprocedure, p.proowner::regrole,
                array(select unnest(p.proacl::text[]) order by 1), p.prosecdef, p.proconfig, p.provolatile, md5(p.prosrc))
                from pg_proc p join ns on ns.oid = p.pronamespace
              union all
              select format('type %s (%s)', t.oid::regtype, (select string_agg(e.enumlabel, ', ' order by e.enumsortorder) from pg_enum e where e.enumtypid = t.oid))
                from pg_type t join ns on ns.oid = t.typnamespace where t.typtype = 'e'
              union all
              select format('default privileges of %s on %s: %s', d.defaclrole::regrole, d.defaclobjtype, array(select unnest(d.defaclacl::text[]) order by 1)) from pg_default_acl d
              union all
              select format('database acl=%s', array(select unnest(datacl::text[]) order by 1)) from pg_database where datname = current_database()
              union all
              select format('process job table %s', job_table) from public.levee_process_job_table
            ) catalog(line)
            """)).Split('\n');

        public ValueTask DisposeAsync() => _container.DisposeAsync();
    }

    /// <summary>dev's run, as <c>DevDatabase.ProvisionAsync</c> makes it: Levee's schema and Oxbow's unless the app's migrations make them, the migrations, then the grants.</summary>
    private static async Task DevAsync(Database database, bool byMigration)
    {
        if (!byMigration)
        {
            await database.RunAsync(OwnerSetup.LeveeSchema("public") + "\n" + OwnerSetup.JobsSchema());
        }
        else
        {
            await database.MigrateAsync();
        }
        await database.RunAsync(OwnerSetup.Grants("public", "app", "jobs"));
    }

    [Fact]
    public async Task Create_run_twice_leaves_the_catalog_Create_run_once_left()
    {
        await using var database = await Database.StartAsync();
        await database.RunAsync(LeveeSchema.Create() + "\n" + LeveeJobsSchema.Create());
        await database.RunAsync(OwnerSetup.Grants("public", "app", "jobs"));
        var once = await database.CatalogAsync();
        await database.WriteAsync("acme", "");

        await database.RunAsync(LeveeSchema.Create() + "\n" + LeveeJobsSchema.Create());

        Assert.Equal(once, await database.CatalogAsync());
        await database.RunAsync(OwnerSetup.Grants("public", "app", "jobs"));
        Assert.Equal(once, await database.CatalogAsync());
        await database.WriteAsync("acme", "");
        Assert.Equal("2", await database.TextAsync("select count(*) from levee_audit"));
    }

    [Fact]
    public async Task Dev_then_the_apps_first_migration_making_Levees_schema_again_applies_and_keeps_what_was_written()
    {
        await using var database = await Database.StartAsync();
        // dev before the app has a migration: it makes Levee's schema and Oxbow's tables itself.
        await DevAsync(database, byMigration: false);
        await database.WriteAsync("acme", "");
        await database.RunAsync("insert into oxbow_job (kind, args) values ('probe', '{}')");
        var audit = await database.TextAsync("select pg_relation_filenode('public.levee_audit')::text");

        // dev again once the app has its first migration, which makes them again.
        await DevAsync(database, byMigration: true);

        Assert.Equal("20261130000000_Init", await database.TextAsync("""select string_agg("MigrationId", ',') from "__EFMigrationsHistory" """));
        Assert.Equal(audit, await database.TextAsync("select pg_relation_filenode('public.levee_audit')::text"));
        Assert.Equal("1", await database.TextAsync("select count(*) from levee_audit"));
        Assert.Equal("1", await database.TextAsync("select count(*) from oxbow_job"));
        await database.WriteAsync("acme", "after");
        await database.WriteAsync("globex", "theirs");
        Assert.Equal("1", await ReadAsync(database.App, "acme", "select count(*) from notes"));

        await using var reverse = await Database.StartAsync();
        await DevAsync(reverse, byMigration: true);
        await reverse.RunAsync(OwnerSetup.LeveeSchema("public") + "\n" + OwnerSetup.JobsSchema());
        await reverse.RunAsync(OwnerSetup.Grants("public", "app", "jobs"));
        Assert.Equal(await reverse.CatalogAsync(), await database.CatalogAsync());
    }

    [Fact]
    public async Task The_apps_first_migration_then_dev_making_them_again_keeps_what_was_written()
    {
        await using var database = await Database.StartAsync();
        await DevAsync(database, byMigration: true);
        await database.WriteAsync("acme", "before");
        await database.RunAsync("insert into oxbow_job (kind, args) values ('probe', '{}')");
        var catalog = await database.CatalogAsync();

        await database.RunAsync(OwnerSetup.LeveeSchema("public") + "\n" + OwnerSetup.JobsSchema());
        await database.RunAsync(OwnerSetup.Grants("public", "app", "jobs"));

        Assert.Equal(catalog, await database.CatalogAsync());
        Assert.Equal("1", await database.TextAsync("select count(*) from levee_audit"));
        Assert.Equal("1", await database.TextAsync("select count(*) from oxbow_job"));
        Assert.Equal("before", await ReadAsync(database.App, "acme", "select string_agg(\"Text\", ',') from notes"));
    }

    /// <summary>
    /// An installation from alpha.5, as its own <c>dotnet levee db schema --jobs</c>, <c>grants</c> and <c>drain</c> made it:
    /// <c>Create</c> brings it to what a fresh one is, as <c>Upgrade</c> would, and rewrites no record.
    /// </summary>
    [Fact]
    public async Task Create_on_an_installation_from_alpha5_upgrades_it_to_a_fresh_ones_catalog_and_rewrites_no_record()
    {
        await using var alpha5 = await Database.StartAsync();
        await alpha5.RunAsync(OwnerSetup.Roles("drain"));
        foreach (var file in new[] { "schema.sql", "grants.sql", "drain.sql" })
        {
            await alpha5.RunAsync(await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Upgrades", "alpha.5", file), Ct));
        }
        await alpha5.RunAsync(PostgresFixture.OxbowUpgrade + "\ncreate table notes (\"Id\" uuid primary key, \"Tenant\" text, \"Text\" text);"
            + LeveeSchema.Isolation("notes", "Tenant") + LeveeSchema.Grants("app", "public", LeveeJobsSchema.Grants("app", "jobs")));
        await alpha5.WriteAsync("acme", "before");
        var audit = await alpha5.TextAsync("select pg_relation_filenode('public.levee_audit')::text");

        await alpha5.RunAsync(LeveeSchema.Create() + "\n" + LeveeSchema.Modules(LeveeComposition.Modules) + "\n" + LeveeJobsSchema.Create());
        await alpha5.RunAsync(LeveeSchema.Grants("app", "public", LeveeJobsSchema.Grants("app", "jobs")) + "\n" + LeveeSchema.DrainGrants("drain"));

        Assert.Equal(audit, await alpha5.TextAsync("select pg_relation_filenode('public.levee_audit')::text"));
        Assert.Equal("before", await ReadAsync(alpha5.App, "acme", "select string_agg(\"Text\", ',') from notes"));
        Assert.Equal("1", await alpha5.TextAsync("select count(*) from levee_audit"));
        await using var fresh = await Database.StartAsync();
        await fresh.RunAsync(OwnerSetup.Roles("drain"));
        await fresh.RunAsync(LeveeSchema.Create() + "\n" + LeveeSchema.Modules(LeveeComposition.Modules) + "\n" + LeveeJobsSchema.Create());
        await fresh.RunAsync("create table notes (\"Id\" uuid primary key, \"Tenant\" text, \"Text\" text);" + LeveeSchema.Isolation("notes", "Tenant"));
        await fresh.RunAsync(LeveeSchema.Grants("app", "public", LeveeJobsSchema.Grants("app", "jobs")) + "\n" + LeveeSchema.DrainGrants("drain"));
        Assert.Equal(await fresh.CatalogAsync(), await alpha5.CatalogAsync());
    }

    /// <summary>One value, as <paramref name="connection"/>'s role reads it in <paramref name="tenant"/>'s scope.</summary>
    private static async Task<string> ReadAsync(string connection, string tenant, string sql)
    {
        await using var open = new NpgsqlConnection(connection);
        await open.OpenAsync(Ct);
        await using var transaction = await open.BeginTransactionAsync(Ct);
        await using (var scope = new NpgsqlCommand($"select set_config('levee.scope', '{tenant}', true)", open, transaction))
        {
            await scope.ExecuteNonQueryAsync(Ct);
        }
        await using var read = new NpgsqlCommand(sql, open, transaction);
        return (await read.ExecuteScalarAsync(Ct))?.ToString() ?? "";
    }
}
