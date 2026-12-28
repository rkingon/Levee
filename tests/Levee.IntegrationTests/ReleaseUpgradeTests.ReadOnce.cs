using Levee.EntityFrameworkCore;
using Levee.Oxbow;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;

namespace Levee.IntegrationTests;

/// <summary>
/// Each of Levee's calls in a policy read once a statement (0.18.0): what this release's installers write, and what its upgrade
/// moves an installation 0.17.2 made to, its app's tables isolated by that release's own CLI (<c>Upgrades/0.17.2/isolation.sql</c>),
/// in one transaction, the app's own policies left as they are; proven as the policies Postgres prints and as the rows the
/// runtime role reads and writes.
/// </summary>
public sealed partial class ReleaseUpgradeTests
{
    private static readonly Guid Acme = Guid.Parse("0193c2a4-5e6f-7a8b-9c0d-1e2f3a4b5c61");
    private static readonly Guid Globex = Guid.Parse("0193c2a4-5e6f-7a8b-9c0d-1e2f3a4b5c62");
    private static readonly Guid Crew = Guid.Parse("0193c2a4-5e6f-7a8b-9c0d-1e2f3a4b5c63");

    /// <summary>A table of each isolation, of each key type Levee takes, a child under its root, and one held by holder.</summary>
    private const string OnceTables = """
        create table ro_notes (id uuid primary key default gen_random_uuid(), tenant text not null);
        create table ro_wide (id uuid primary key default gen_random_uuid(), workspace varchar(16) not null);
        create table ro_guids (id uuid primary key default gen_random_uuid(), tenant uuid not null);
        create table ro_numbers (id uuid primary key default gen_random_uuid(), workspace integer not null);
        create table ro_plans (id uuid primary key default gen_random_uuid(), workspace text not null);
        create table ro_projects (id text primary key, org uuid not null);
        create table ro_org_members (id uuid primary key default gen_random_uuid(), org uuid not null);
        create table ro_countries (code text primary key);
        create table ro_secrets (id uuid primary key default gen_random_uuid(), value text not null);
        create table ro_crews (id uuid primary key, tenant text not null);
        create table ro_hands (id uuid primary key, crew_id uuid not null, tenant text not null);
        create table ro_held (id uuid primary key default gen_random_uuid(), tenant text not null, holder text);
        """;

    /// <summary>What <c>isolation.sql</c> ran, by this release's installers.</summary>
    private static string OnceInstalled() => string.Concat(
        LeveeSchema.Isolation("ro_notes", "tenant"), LeveeSchema.Isolation("ro_wide", "workspace"), LeveeSchema.Isolation("ro_guids", "tenant"),
        LeveeSchema.PartitionIsolation("ro_numbers", "workspace"), LeveeSchema.PartitionReadOnly("ro_plans", "workspace"), LeveeSchema.Shared("ro_projects"),
        LeveeSchema.ScopeParents("ro_projects", "id", "org"), LeveeSchema.ParentIsolation("ro_org_members", "org"), LeveeSchema.Shared("ro_countries"),
        LeveeSchema.PlatformOnly("ro_secrets"), LeveeSchema.Isolation("ro_crews", "tenant"), LeveeSchema.Isolation("ro_hands", "tenant"),
        LeveeSchema.ChildOf("ro_hands", "crew_id", "ro_crews", "id", "tenant"), LeveeSchema.Isolation("ro_held", "tenant"),
        LeveeSchema.HolderIsolation("ro_held", "holder"));

    private static string OnceSeeded() => PostgresFixture.Held<ReadOnceCrewsDb>() + $"""
        insert into ro_notes (tenant) values ('acme'), ('globex');
        insert into ro_wide (workspace) values ('acme'), ('globex');
        insert into ro_guids (tenant) values ('{Acme}'), ('{Globex}');
        insert into ro_numbers (workspace) values (1), (2);
        insert into ro_plans (workspace) values ('acme'), ('globex');
        insert into ro_projects values ('acme', '{Acme}'), ('globex', '{Globex}');
        insert into ro_org_members (org) values ('{Acme}'), ('{Globex}');
        insert into ro_countries values ('nz'), ('ie');
        insert into ro_secrets (value) values ('kept');
        insert into ro_crews values ('{Crew}', 'acme'), (gen_random_uuid(), 'globex');
        insert into ro_hands values (gen_random_uuid(), '{Crew}', 'acme');
        insert into ro_held (tenant, holder) values ('acme', 'h1'), ('acme', null), ('acme', 'h2'), ('globex', 'h1');
        """;

    /// <summary>
    /// Every policy here as Postgres prints it with Levee's schema on the search path, a line each: its table, name, roles,
    /// command, using and check. The app's tables named <c>ro_</c>, and Levee's records' holder reads.
    /// </summary>
    private const string OncePolicies = """
        select string_agg(format('%s %s %s %s using=%s check=%s', tablename, policyname, roles, cmd, qual, with_check), E'\n' order by tablename, policyname)
        from pg_policies where schemaname = 'public' and ((tablename like 'ro\_%' and tablename not like 'ro\_look\_%') or policyname = 'levee_holder_reads')
        """;

    /// <summary>
    /// Each policy <see cref="OncePolicies"/> prints, as this release writes it: each of Levee's calls in a subquery. Before the
    /// grants run on this release's upgrade, a record it added has no holder's reads yet (<paramref name="granted"/>).
    /// </summary>
    private static string OnceExpected(bool granted = true)
    {
        const string Platform = "( SELECT levee_platform() AS levee_platform)";
        static string Key(string key) => $"(( SELECT NULLIF({key}, ''::text) AS \"nullif\") COLLATE \"C\")";
        static string Owns(string owner, string key) => $"({Platform} OR ({owner} = {Key(key)}))";
        const string Scope = "levee_scope()";
        const string Partition = "split_part(levee_scope(), ':'::text, 1)";
        var holder = $"(( SELECT levee_holders_any() AS levee_holders_any) OR (holder IS NULL) OR (holder = {Key("levee_holder()")}))";
        const string Reads = "(( SELECT levee_holders_any() AS levee_holders_any) OR ((NOT every_holder) AND (COALESCE(holder, ''::text) = ANY "
            + "(ARRAY[''::text, ( SELECT levee_holder() AS levee_holder)]))))";
        string All(string table, string policy, string predicate) => $"{table} {policy} {{public}} ALL using={predicate} check={predicate}";
        string[] lines =
        [
            .. new[] { "levee_audit", "levee_audit_aggregate", "levee_audit_part", "levee_billed_send", "levee_once" }.Concat(granted ? ["levee_usage"] : [])
                .Select(t => $"{t} levee_holder_reads {{app}} SELECT using={Reads} check="),
            All("ro_countries", "levee_shared_write", Platform),
            "ro_countries levee_shared_read {public} SELECT using=true check=",
            All("ro_crews", "levee_scope", Owns("tenant", Scope)),
            All("ro_guids", "levee_scope", Owns("(tenant)::text", Scope)),
            All("ro_hands", "levee_scope", Owns("tenant", Scope)),
            All("ro_held", "levee_holder", holder),
            All("ro_held", "levee_scope", Owns("tenant", Scope)),
            All("ro_notes", "levee_scope", Owns("tenant", Scope)),
            All("ro_numbers", "levee_scope", Owns("(workspace)::text", Partition)),
            $"ro_org_members levee_parent_read {{public}} SELECT using={Owns("(org)::text", "levee_parent()")} check=",
            All("ro_org_members", "levee_parent_write", Platform),
            $"ro_plans levee_partition_read {{public}} SELECT using={Owns("workspace", Partition)} check=",
            All("ro_plans", "levee_partition_write", Platform),
            "ro_projects levee_shared_read {public} SELECT using=true check=",
            All("ro_projects", "levee_shared_write", Platform),
            All("ro_secrets", "levee_platform_only", Platform),
            All("ro_wide", "levee_scope", Owns("(workspace)::text", Scope)),
        ];
        return string.Join("\n", lines.Order(StringComparer.Ordinal));
    }

    /// <summary>
    /// Policies under Levee's names that no installer of Levee's wrote, or wrote and then the app changed: each the moving
    /// upgrade must leave as it is.
    /// </summary>
    private const string Lookalikes = """
        create role ro_other nologin;
        create table ro_look_or (id uuid primary key, tenant text not null);
        create table ro_look_role (id uuid primary key);
        create table ro_look_numeric (id uuid primary key, account numeric not null);
        create table ro_look_operator (id uuid primary key, tenant text not null);
        create table ro_look_other (id uuid primary key, tenant text not null);
        create table ro_look_check (id uuid primary key, tenant text not null);
        create table ro_look_nocheck (id uuid primary key, tenant text not null);
        alter table ro_look_or enable row level security, force row level security;
        alter table ro_look_role enable row level security, force row level security;
        alter table ro_look_numeric enable row level security, force row level security;
        alter table ro_look_operator enable row level security, force row level security;
        alter table ro_look_other enable row level security, force row level security;
        alter table ro_look_check enable row level security, force row level security;
        alter table ro_look_nocheck enable row level security, force row level security;
        create policy levee_scope on ro_look_or
          using (levee_platform() or tenant = nullif(levee_scope(), '') collate "C" or tenant = 'everyone')
          with check (levee_platform() or tenant = nullif(levee_scope(), '') collate "C" or tenant = 'everyone');
        create policy levee_platform_only on ro_look_role to app using (levee_platform()) with check (levee_platform());
        create policy levee_scope on ro_look_numeric
          using (levee_platform() or (account)::text operator(pg_catalog.=) nullif(levee_scope(), '') collate pg_catalog."C")
          with check (levee_platform() or (account)::text operator(pg_catalog.=) nullif(levee_scope(), '') collate pg_catalog."C");
        create schema ro_lookops;
        create function ro_lookops.same(text, text) returns boolean language sql immutable as $$ select $1 = $2 $$;
        create operator ro_lookops.= (leftarg = text, rightarg = text, function = ro_lookops.same);
        create policy levee_scope on ro_look_operator
          using (levee_platform() or tenant operator(ro_lookops.=) (nullif(levee_scope(), '') collate "C"))
          with check (levee_platform() or tenant operator(ro_lookops.=) (nullif(levee_scope(), '') collate "C"));
        create schema ro_lookother;
        create function ro_lookother.levee_platform() returns boolean language sql stable as $$ select false $$;
        create policy levee_scope on ro_look_other
          using (ro_lookother.levee_platform() or tenant operator(pg_catalog.=) nullif(levee_scope(), '') collate pg_catalog."C")
          with check (ro_lookother.levee_platform() or tenant operator(pg_catalog.=) nullif(levee_scope(), '') collate pg_catalog."C");
        create policy levee_scope on ro_look_check
          using (levee_platform() or tenant operator(pg_catalog.=) nullif(levee_scope(), '') collate pg_catalog."C")
          with check (true);
        create policy levee_scope on ro_look_nocheck
          using (levee_platform() or tenant operator(pg_catalog.=) nullif(levee_scope(), '') collate pg_catalog."C");
        grant select, insert, update, delete on ro_look_or, ro_look_role, ro_look_numeric, ro_look_operator, ro_look_other, ro_look_check, ro_look_nocheck to app;
        -- Levee's records' holder reads, to a role that isn't the runtime role's alone: the grants make them again, the upgrade doesn't.
        drop policy levee_holder_reads on levee_once;
        create policy levee_holder_reads on levee_once as restrictive for select to ro_other
          using (levee_holders_any() or (not every_holder and coalesce(holder, '') in ('', levee_holder())));
        drop policy levee_holder_reads on levee_billed_send;
        create policy levee_holder_reads on levee_billed_send as restrictive for select to app, ro_other
          using (levee_holders_any() or (not every_holder and coalesce(holder, '') in ('', levee_holder())));
        """;

    private const string LookalikePolicies = """
        select string_agg(format('%s %s %s %s using=%s check=%s', tablename, policyname, roles, cmd, qual, with_check), E'\n' order by tablename, policyname)
        from pg_policies where schemaname = 'public' and (tablename like 'ro\_look\_%' or (policyname = 'levee_holder_reads' and tablename in ('levee_once', 'levee_billed_send')))
        """;

    /// <summary>
    /// An installation of 0.17.2, its app's tables isolated as that release's CLI printed it, with lookalikes of the app's own:
    /// the upgrade, as a migration runs it (one transaction), moves every policy Levee wrote to read each call once a
    /// statement, exactly as this release installs it, and leaves each lookalike byte for byte; the deploy's grants failing after
    /// it changes none of that, and run again, then the whole deploy again, change nothing more. The installation is then the
    /// one this release makes, and as the runtime role each tenant reads and writes its own rows alone; the Host's start names the
    /// lookalikes it holds no proof of, and nothing once they're gone, a child and its root among them.
    /// </summary>
    [Fact]
    public async Task An_installation_of_0_17_2_reads_each_call_once_a_statement_once_upgraded_its_apps_own_policies_left()
    {
        var upgrades = Path.Combine(AppContext.BaseDirectory, "Upgrades", "0.17.2");
        var owner = await InstalledAsync("once",
            await File.ReadAllTextAsync(Path.Combine(upgrades, "schema.sql"), Ct),
            await File.ReadAllTextAsync(Path.Combine(upgrades, "grants.sql"), Ct));
        await OwnerAsync(owner, OnceTables + await File.ReadAllTextAsync(Path.Combine(upgrades, "isolation.sql"), Ct) + OnceSeeded() + Lookalikes);
        var app = AppOf(owner);
        var bare = (string?)await OwnerScalarAsync(owner, OncePolicies);
        var lookalikes = (string?)await OwnerScalarAsync(owner, LookalikePolicies);

        Assert.Contains("ro_notes levee_scope {public} ALL using=(levee_platform() OR (tenant = (NULLIF(levee_scope(), ''::text) COLLATE \"C\")))", bare, StringComparison.Ordinal);
        await OwnsItsRowsAsync(app);

        await OwnerAsync(owner, PostgresFixture.SchemaUpgrade);

        // The holder reads the lookalikes took over are the grants' to make again, below.
        string[] Moved(object? policies) => [.. ((string)policies!).Split('\n').Where(l => !l.StartsWith("levee_once levee_holder_reads", StringComparison.Ordinal)
            && !l.StartsWith("levee_billed_send levee_holder_reads", StringComparison.Ordinal))];
        Assert.Equal(Moved(OnceExpected(granted: false)), Moved(await OwnerScalarAsync(owner, OncePolicies)));
        Assert.Equal(lookalikes, await OwnerScalarAsync(owner, LookalikePolicies));

        await using (var connection = new NpgsqlConnection(owner))
        {
            await connection.OpenAsync(Ct);
            await using var deploy = await connection.BeginTransactionAsync(Ct);
            await using var grants = new NpgsqlCommand($"{PostgresFixture.Modules}\n{PostgresFixture.Grants}\ndo $$ begin raise exception 'the deploy failed'; end $$;", connection, deploy);
            await Assert.ThrowsAsync<PostgresException>(() => grants.ExecuteNonQueryAsync(Ct));
        }
        Assert.Equal(lookalikes, await OwnerScalarAsync(owner, LookalikePolicies));
        await OwnerAsync(owner, PostgresFixture.Modules + "\n" + PostgresFixture.Grants);
        var deployed = await CatalogAsync(owner);
        await OwnerAsync(owner, PostgresFixture.SchemaUpgrade);
        await OwnerAsync(owner, PostgresFixture.Modules + "\n" + PostgresFixture.Grants);

        Assert.Equal(OnceExpected(), await OwnerScalarAsync(owner, OncePolicies));
        Assert.Equal("", string.Join("\n", (await CatalogAsync(owner)).Except(deployed).Concat(deployed.Except(await CatalogAsync(owner)))));
        Assert.Equal(
            ((string)lookalikes!).Split('\n').Where(l => l.StartsWith("ro_look_", StringComparison.Ordinal)),
            ((string)(await OwnerScalarAsync(owner, LookalikePolicies))!).Split('\n').Where(l => l.StartsWith("ro_look_", StringComparison.Ordinal)));
        await OwnsItsRowsAsync(app);
        var named = await OnceProblemsAsync(app);
        Assert.Contains(named, p => p.Contains("ro_look_or (levee_scope)", StringComparison.Ordinal));
        Assert.Contains(named, p => p.Contains("ro_look_numeric.account numeric (levee_scope)", StringComparison.Ordinal));

        await OwnerAsync(owner, "drop table ro_look_or, ro_look_role, ro_look_numeric, ro_look_operator, ro_look_other, ro_look_check, ro_look_nocheck;");
        var fresh = await InstalledAsync("once_fresh", LeveeSchema.Create("public") + "\n" + OxbowSql.Create("public"), PostgresFixture.Modules + "\n" + PostgresFixture.Grants);
        await OwnerAsync(fresh, OnceTables + OnceInstalled() + OnceSeeded() + PostgresFixture.Grants);

        Assert.Empty(await OnceProblemsAsync(app));
        var (made, brought) = (await CatalogAsync(fresh), await CatalogAsync(owner));
        Assert.Equal("", string.Join("\n", made.Except(brought)));
        Assert.Equal("", string.Join("\n", brought.Except(made)));
    }

    /// <summary>
    /// This release's installers, on a database they made: each of Levee's calls read once a statement, as Postgres plans it
    /// (an InitPlan), and as the runtime role each tenant reads and writes its own rows alone; the Host's start holds every table.
    /// </summary>
    [Fact]
    public async Task Each_installer_reads_each_call_once_a_statement_and_holds_each_tenant_to_its_rows()
    {
        var owner = await InstalledAsync("once_made", LeveeSchema.Create("public") + "\n" + OxbowSql.Create("public"), PostgresFixture.Modules + "\n" + PostgresFixture.Grants);
        await OwnerAsync(owner, OnceTables + OnceInstalled() + OnceSeeded() + PostgresFixture.Grants);
        var app = AppOf(owner);

        Assert.Equal(OnceExpected(), await OwnerScalarAsync(owner, OncePolicies));
        var plan = await ProofAsync(app, Scoped("acme"), "explain (costs off) select count(*) from ro_notes where tenant = 'acme'");
        Assert.Contains("InitPlan", plan, StringComparison.Ordinal);
        await OwnsItsRowsAsync(app);
        Assert.Empty(await OnceProblemsAsync(app));
    }

    /// <summary>
    /// An upgrade refused partway through its moves (here by an event trigger of the owner's, after the root's policy moved
    /// and at its child's) leaves every policy as 0.17.2 wrote it, the root's with its child's; run again once nothing refuses
    /// it, it moves them all.
    /// </summary>
    [Fact]
    public async Task An_upgrade_refused_partway_through_its_moves_leaves_every_policy_as_it_was_and_moves_them_all_run_again()
    {
        var upgrades = Path.Combine(AppContext.BaseDirectory, "Upgrades", "0.17.2");
        var owner = await InstalledAsync("once_refused",
            await File.ReadAllTextAsync(Path.Combine(upgrades, "schema.sql"), Ct),
            await File.ReadAllTextAsync(Path.Combine(upgrades, "grants.sql"), Ct));
        await OwnerAsync(owner, OnceTables + await File.ReadAllTextAsync(Path.Combine(upgrades, "isolation.sql"), Ct) + OnceSeeded() + """
            create function ro_refuse() returns event_trigger language plpgsql as $$
            begin
              if exists (select 1 from pg_event_trigger_ddl_commands() c where c.command_tag = 'ALTER POLICY' and c.object_identity like '% on public.ro_hands') then
                raise exception 'refused at the child';
              end if;
            end $$;
            create event trigger ro_refuse on ddl_command_end execute function ro_refuse();
            """);
        var before = await OwnerScalarAsync(owner, OncePolicies);

        var refused = await Assert.ThrowsAsync<PostgresException>(() => OwnerAsync(owner, PostgresFixture.SchemaUpgrade));

        Assert.Contains("refused at the child", refused.MessageText, StringComparison.Ordinal);
        Assert.Equal(before, await OwnerScalarAsync(owner, OncePolicies));
        await OwnerAsync(owner, "drop event trigger ro_refuse;");
        await OwnerAsync(owner, PostgresFixture.SchemaUpgrade);
        Assert.Equal(OnceExpected(granted: false), await OwnerScalarAsync(owner, OncePolicies));
    }

    private static string Scoped(string scope, string? holder = null, bool every = false) =>
        $"select set_config('levee.scope', '{scope}', true), set_config('levee.holder', '{holder}', true), set_config('levee.holders', '{(every ? "any" : "")}', true);";

    /// <summary>
    /// As the runtime role, each table's rows as its isolation holds them: what each scope reads, and each write outside it
    /// refused by row-level security, every write rolled back.
    /// </summary>
    private static async Task OwnsItsRowsAsync(string app)
    {
        (string Settings, string Sql, string Answer)[] proofs =
        [
            (Scoped("acme"), "select count(*) from ro_notes", "1"),
            (Scoped("acme"), "select count(*) from ro_wide", "1"),
            (Scoped(Acme.ToString()), "select count(*) from ro_guids", "1"),
            (Scoped("1:live"), "select count(*) from ro_numbers", "1"),
            (Scoped("2:test"), "select count(*) from ro_numbers where workspace = 2", "1"),
            (Scoped("acme:live"), "select count(*) from ro_plans", "1"),
            (Scoped("acme"), "select count(*) from ro_projects", "2"),
            (Scoped("acme"), "select count(*) from ro_org_members", "1"),
            (Scoped("acme"), "select count(*) from ro_countries", "2"),
            (Scoped("acme"), "select count(*) from ro_secrets", "0"),
            (Scoped("acme"), "select count(*) from ro_crews", "1"),
            (Scoped("acme"), "select count(*) from ro_hands", "1"),
            (Scoped("acme", "h1"), "select count(*) from ro_held", "2"),
            (Scoped("acme", every: true), "select count(*) from ro_held", "3"),
            (Scoped("globex", "h1"), "select count(*) from ro_held", "1"),
            (Scoped("acme"), "insert into ro_notes (tenant) values ('acme') returning 1", "1"),
            (Scoped("acme"), "insert into ro_notes (tenant) values ('globex') returning 1", PostgresErrorCodes.InsufficientPrivilege),
            (Scoped("acme"), "update ro_wide set workspace = 'globex' returning 1", PostgresErrorCodes.InsufficientPrivilege),
            (Scoped("1:live"), "update ro_numbers set workspace = 2 returning 1", PostgresErrorCodes.InsufficientPrivilege),
            (Scoped("acme:live"), "insert into ro_plans (workspace) values ('acme') returning 1", PostgresErrorCodes.InsufficientPrivilege),
            (Scoped("acme"), "insert into ro_org_members (org) values (gen_random_uuid()) returning 1", PostgresErrorCodes.InsufficientPrivilege),
            (Scoped("acme"), "insert into ro_countries values ('fr') returning 1", PostgresErrorCodes.InsufficientPrivilege),
            (Scoped("acme"), "insert into ro_secrets (value) values ('mine') returning 1", PostgresErrorCodes.InsufficientPrivilege),
            (Scoped("acme", "h1"), "insert into ro_held (tenant, holder) values ('acme', 'h2') returning 1", PostgresErrorCodes.InsufficientPrivilege),
            (Scoped("acme", "h1"), "insert into ro_held (tenant, holder) values ('acme', 'h1') returning 1", "1"),
        ];
        foreach (var (settings, sql, answer) in proofs)
        {
            Assert.Equal((sql, settings, answer), (sql, settings, await ProofAsync(app, settings, sql)));
        }
    }

    /// <summary>What <paramref name="sql"/> answers as the runtime role after <paramref name="settings"/>, its first column's text or its refusal's SQL state, rolled back.</summary>
    private static async Task<string> ProofAsync(string app, string settings, string sql)
    {
        await using var connection = new NpgsqlConnection(app);
        await connection.OpenAsync(Ct);
        await using var tx = await connection.BeginTransactionAsync(Ct);
        await using (var set = new NpgsqlCommand(settings, connection, tx))
        {
            await set.ExecuteNonQueryAsync(Ct);
        }
        try
        {
            await using var command = new NpgsqlCommand(sql, connection, tx);
            await using var reader = await command.ExecuteReaderAsync(Ct);
            var lines = new List<string>();
            while (await reader.ReadAsync(Ct))
            {
                lines.Add(Convert.ToString(reader.GetValue(0), System.Globalization.CultureInfo.InvariantCulture)!);
            }
            return string.Join("\n", lines);
        }
        catch (PostgresException refused)
        {
            return refused.SqlState;
        }
        finally
        {
            await tx.RollbackAsync(Ct);
        }
    }

    /// <summary>The Host's start's isolation check, for a model whose aggregate is the crews and their hands.</summary>
    private static async Task<IReadOnlyList<string>> OnceProblemsAsync(string app)
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(app));
        builder.Services.AddDbContext<ReadOnceCrewsDb>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));
        builder.Services.AddLeveePostgres<ReadOnceCrewsDb>();
        builder.Services.AddLeveeOxbow(null);
        using var host = builder.Build();
        await using var scope = host.Services.CreateAsyncScope();
        return await new IsolationAtStart<ReadOnceCrewsDb>().ProblemsAsync(scope.ServiceProvider, Ct);
    }
}

/// <summary>Its crews and hands as the read-once upgrade's installation keeps them.</summary>
internal sealed class ReadOnceCrewsDb(DbContextOptions<ReadOnceCrewsDb> options) : CrewsDb(options, "ro_crews", "ro_hands");
