using Levee.EntityFrameworkCore;
using Levee.Generated;
using Levee.Oxbow;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;

namespace Levee.IntegrationTests;

/// <summary>
/// A holder inside a scope (EnableScopeHolderIsolation), read and written as the app's role: sibling holders never reach each
/// other's rows, the scope's unheld rows are everyone's in it, no holder sees none held, and every holder's reach is declared.
/// </summary>
public sealed class HolderIsolationTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>The settings the unit of work sets, as one transaction of the app's role has them.</summary>
    private sealed record As(string Scope, string Holder = "", bool Any = false, bool Platform = false);

    /// <summary><paramref name="sql"/> as the runtime role: its answer (the rows a write touched), or the SQLSTATE refusing it.</summary>
    private async Task<(object? Answer, string? Refused)> AsAppAsync(As at, string sql)
    {
        await using var db = new NpgsqlConnection(postgres.App);
        await db.OpenAsync(Ct);
        await using var tx = await db.BeginTransactionAsync(Ct);
        await using (var set = new NpgsqlCommand(
            "select set_config('levee.scope', $1, true), set_config('levee.holder', $2, true), set_config('levee.holders', $3, true), set_config('levee.platform', $4, true)",
            db, tx)
        {
            Parameters = { new() { Value = at.Scope }, new() { Value = at.Holder }, new() { Value = at.Any ? "any" : "" }, new() { Value = at.Platform ? "on" : "off" } },
        })
        {
            await set.ExecuteNonQueryAsync(Ct);
        }
        await using var command = new NpgsqlCommand(sql, db, tx);
        try
        {
            var answer = sql.StartsWith("select", StringComparison.Ordinal) ? await command.ExecuteScalarAsync(Ct) : await command.ExecuteNonQueryAsync(Ct);
            await tx.CommitAsync(Ct);
            return (answer, null);
        }
        catch (PostgresException e)
        {
            return (null, e.SqlState);
        }
    }

    private async Task<string> SeenAsync(As at, string table) =>
        (string)(await AsAppAsync(at, $"""select coalesce(string_agg("Name", ',' order by "Name"), '') from {table}""")).Answer!;

    private Task<string> PoliciesAsync(string table) =>
        postgres.TextAsync($"select string_agg(polname, ',' order by polname) from pg_policy where polrelid = '{table}'::regclass");

    /// <summary>A project's table of its agents' connections, its rows written before any policy: acme's two agents' and its own, and globex's.</summary>
    private async Task HeldTableAsync(string table, string isolation)
    {
        await postgres.ExecuteAsync($"""
            create table {table} ("Id" uuid primary key default gen_random_uuid(), "Project" text not null, "Holder" text, "Name" text not null);
            insert into {table} ("Project", "Holder", "Name") values ('acme', 'agent:1', 'a1'), ('acme', 'agent:2', 'a2'), ('acme', null, 'p'),
              ('globex', 'agent:1', 'g1'), ('globex', null, 'gp');
            {isolation}
            {LeveeSchema.HolderIsolation(table, "Holder")}
            """);
    }

    [Fact]
    public async Task Sibling_holders_never_read_each_others_rows_and_the_projects_are_everyones()
    {
        await HeldTableAsync("held_reads", LeveeSchema.Isolation("held_reads", "Project"));

        Assert.Equal("a1,p", await SeenAsync(new As("acme", "agent:1"), "held_reads"));
        Assert.Equal("a2,p", await SeenAsync(new As("acme", "agent:2"), "held_reads"));
        Assert.Equal("p", await SeenAsync(new As("acme"), "held_reads"));
        Assert.Equal("a1,a2,p", await SeenAsync(new As("acme", Any: true), "held_reads"));
        // The same holder's key in another project is another holder: the scope holds first.
        Assert.Equal("g1,gp", await SeenAsync(new As("globex", "agent:1"), "held_reads"));
        // Closed for the platform too, until it declares every holder.
        Assert.Equal("gp,p", await SeenAsync(new As("", Platform: true), "held_reads"));
        Assert.Equal("a1,a2,g1,gp,p", await SeenAsync(new As("", Any: true, Platform: true), "held_reads"));
        // A key spelled another way is another holder.
        Assert.Equal("p", await SeenAsync(new As("acme", "AGENT:1"), "held_reads"));
        Assert.Equal("levee_holder,levee_scope", await PoliciesAsync("held_reads"));
    }

    [Fact]
    public async Task A_holder_writes_its_own_rows_and_the_projects_and_never_a_siblings()
    {
        await HeldTableAsync("held_writes", LeveeSchema.Isolation("held_writes", "Project"));
        var one = new As("acme", "agent:1");

        Assert.Equal(0, (await AsAppAsync(one, """update held_writes set "Name" = 'taken' where "Name" = 'a2'""")).Answer);
        Assert.Equal(0, (await AsAppAsync(one, """delete from held_writes where "Name" = 'a2'""")).Answer);
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege,
            (await AsAppAsync(one, """insert into held_writes ("Project", "Holder", "Name") values ('acme', 'agent:2', 'planted')""")).Refused);
        Assert.Equal(1, (await AsAppAsync(one, """insert into held_writes ("Project", "Holder", "Name") values ('acme', 'agent:1', 'a1b')""")).Answer);
        Assert.Equal(1, (await AsAppAsync(one, """insert into held_writes ("Project", "Holder", "Name") values ('acme', null, 'p2')""")).Answer);
        // A row moved to a sibling is refused as an insert of the sibling's is.
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege,
            (await AsAppAsync(one, """update held_writes set "Holder" = 'agent:2' where "Name" = 'a1b'""")).Refused);
        // Its own row given to the project, and the project's taken as its own: nothing it couldn't already read or change.
        Assert.Equal(1, (await AsAppAsync(one, """update held_writes set "Holder" = null where "Name" = 'a1b'""")).Answer);
        Assert.Equal(1, (await AsAppAsync(one, """update held_writes set "Holder" = 'agent:1' where "Name" = 'p2'""")).Answer);
        // With no holder, a held row is no row to it.
        Assert.Equal(0, (await AsAppAsync(new As("acme"), """update held_writes set "Name" = 'taken' where "Name" = 'a1'""")).Answer);
        Assert.Equal("a1,a1b,a2,p,p2", await SeenAsync(new As("acme", Any: true), "held_writes"));
    }

    /// <summary>Both policies with each call read once a statement, as a later Tool may write them: rows held as they are today.</summary>
    [Fact]
    public async Task A_holder_read_once_a_statement_holds_its_rows_as_today()
    {
        await HeldTableAsync("held_once", LeveeSchema.Isolation("held_once", "Project"));
        await postgres.ExecuteAsync(ReadOnce.Alter("levee_scope", "held_once", ReadOnce.Owns("\"Project\"", ReadOnce.Scope))
            + ReadOnce.Alter("levee_holder", "held_once", ReadOnce.Holder("\"Holder\"")));
        var one = new As("acme", "agent:1");

        Assert.Equal("a1,p", await SeenAsync(one, "held_once"));
        Assert.Equal("p", await SeenAsync(new As("acme"), "held_once"));
        Assert.Equal("a1,a2,p", await SeenAsync(new As("acme", Any: true), "held_once"));
        Assert.Equal("gp,p", await SeenAsync(new As("", Platform: true), "held_once"));
        Assert.Equal("p", await SeenAsync(new As("acme", "AGENT:1"), "held_once"));
        Assert.Equal(0, (await AsAppAsync(one, """update held_once set "Name" = 'taken' where "Name" = 'a2'""")).Answer);
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege,
            (await AsAppAsync(one, """insert into held_once ("Project", "Holder", "Name") values ('acme', 'agent:2', 'planted')""")).Refused);
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege,
            (await AsAppAsync(one, """insert into held_once ("Project", "Holder", "Name") values ('globex', 'agent:1', 'planted')""")).Refused);
        Assert.Equal(1, (await AsAppAsync(one, """insert into held_once ("Project", "Holder", "Name") values ('acme', null, 'p2')""")).Answer);
    }

    [Fact]
    public async Task A_holder_is_held_inside_a_partition_as_inside_a_scope()
    {
        await HeldTableAsync("held_partitions", LeveeSchema.PartitionIsolation("held_partitions", "Project"));

        Assert.Equal("a1,p", await SeenAsync(new As("acme:live", "agent:1"), "held_partitions"));
        Assert.Equal("a2,p", await SeenAsync(new As("acme:test", "agent:2"), "held_partitions"));
    }

    [Fact]
    public async Task Isolating_its_scope_again_keeps_the_table_held()
    {
        await HeldTableAsync("held_again", LeveeSchema.Isolation("held_again", "Project"));

        await postgres.ExecuteAsync(LeveeSchema.Isolation("held_again", "Project"));
        await postgres.ExecuteAsync(LeveeSchema.HolderIsolation("held_again", "Holder"));

        Assert.Equal("levee_holder,levee_scope", await PoliciesAsync("held_again"));
        Assert.Equal("a2,p", await SeenAsync(new As("acme", "agent:2"), "held_again"));
    }

    [Theory]
    [InlineData("shared", "is held by holder (levee_holder)")]
    [InlineData("platform", "has policies of its own (levee_holder)")]
    [InlineData("read-only", "has policies of its own (levee_holder)")]
    public async Task A_held_table_is_never_made_another_scopes_and_its_policies_stay(string to, string refusal)
    {
        var table = $"held_{to.Replace('-', '_')}";
        await HeldTableAsync(table, LeveeSchema.Isolation(table, "Project"));

        var refused = await Assert.ThrowsAsync<PostgresException>(() => postgres.ExecuteAsync(to switch
        {
            "shared" => LeveeSchema.Shared(table),
            "platform" => LeveeSchema.PlatformOnly(table),
            _ => LeveeSchema.PartitionReadOnly(table, "Project"),
        }));

        Assert.Contains(refusal, refused.MessageText, StringComparison.Ordinal);
        Assert.Equal("levee_holder,levee_scope", await PoliciesAsync(table));
        Assert.Equal("a1,p", await SeenAsync(new As("acme", "agent:1"), table));
    }

    [Theory]
    [InlineData("none")]
    [InlineData("shared")]
    public async Task A_holder_is_held_only_inside_one_scopes_isolation(string isolation)
    {
        var table = $"held_inside_{isolation}";
        await postgres.ExecuteAsync($"""
            create table {table} ("Id" uuid primary key, "Project" text not null, "Holder" text);
            {(isolation == "shared" ? LeveeSchema.Shared(table) : "")}
            """);

        var refused = await Assert.ThrowsAsync<PostgresException>(() => postgres.ExecuteAsync(LeveeSchema.HolderIsolation(table, "Holder")));
        await DropAsync(table);

        Assert.Contains("isn't under one scope's isolation alone", refused.MessageText, StringComparison.Ordinal);
    }

    /// <summary>
    /// Founding's probe, as an owner that isn't a superuser has it (row-level security forced on its own tables): the held row
    /// is hidden from the owner across scopes until it reaches every holder, and the probe, run by the app's role through it,
    /// reaches it so and leaves the role's setting as it was. Its own transaction, rolled back: the role is never the server's.
    /// </summary>
    [Fact]
    public async Task A_partition_whose_only_row_is_held_is_taken_by_an_owner_that_isnt_a_superuser()
    {
        await HeldTableAsync("held_founding", LeveeSchema.Isolation("held_founding", "Project"));
        await postgres.ExecuteAsync("""insert into held_founding ("Project", "Holder", "Name") values ('newco', 'agent:9', 'only')""");
        await using var db = new NpgsqlConnection(postgres.Owner);
        await db.OpenAsync(Ct);
        await using var tx = await db.BeginTransactionAsync(Ct);
        async Task<object?> AnswerAsync(string sql)
        {
            await using var command = new NpgsqlCommand(sql, db, tx);
            return await command.ExecuteScalarAsync(Ct);
        }
        await AnswerAsync("""
            create role levee_holder_owner nologin nosuperuser nobypassrls;
            do $$
            declare r record;
            begin
              for r in select c.oid::regclass as t, n.nspname as s from pg_class c join pg_namespace n on n.oid = c.relnamespace
                       where c.relkind in ('r', 'p') and n.nspname not like 'pg\_%' and n.nspname <> 'information_schema' loop
                execute format('grant usage on schema %I to levee_holder_owner', r.s);
                execute format('grant select on %s to levee_holder_owner', r.t);
              end loop;
            end $$;
            grant execute on function levee_scope(), levee_platform(), levee_holder(), levee_holders_any() to levee_holder_owner;
            alter table held_founding owner to levee_holder_owner;
            alter function levee_partition_written(text) owner to levee_holder_owner;
            grant execute on function levee_partition_written(text) to app;
            """);

        await AnswerAsync("set local role levee_holder_owner; select set_config('levee.platform', 'on', true)");
        var unreached = await AnswerAsync("""select exists (select 1 from held_founding where "Project" = 'newco')""");
        await AnswerAsync("select set_config('levee.holders', 'any', true)");
        var reached = await AnswerAsync("""select exists (select 1 from held_founding where "Project" = 'newco')""");
        await AnswerAsync("select set_config('levee.platform', '', true), set_config('levee.holders', 'mine', true); reset role; set local role app");
        var taken = await AnswerAsync("select levee_partition_written('newco')");
        var after = await AnswerAsync("select current_setting('levee.holders', true)");
        await tx.RollbackAsync(Ct);

        Assert.Equal((false, true, true, "mine"), ((bool)unreached!, (bool)reached!, (bool)taken!, (string)after!));
    }

    [Fact]
    public async Task The_declared_holder_is_installed_after_its_scope_and_installing_it_again_changes_nothing()
    {
        await postgres.ExecuteAsync("""
            create table held_declared ("Id" uuid primary key, "Project" text not null, "Holder" text, "Name" text not null);
            insert into held_declared values (gen_random_uuid(), 'acme', 'agent:1', 'a1'), (gen_random_uuid(), 'acme', 'agent:2', 'a2');
            """);

        await postgres.ExecuteAsync(LeveeSchema.DeclaredIsolation(Model("held_declared", HeldInstall.Declared)));
        await postgres.ExecuteAsync(LeveeSchema.DeclaredIsolation(Model("held_declared", HeldInstall.Declared)));

        Assert.Equal("levee_holder,levee_scope", await PoliciesAsync("held_declared"));
        Assert.Equal("a1", await SeenAsync(new As("acme", "agent:1"), "held_declared"));
    }

    [Theory]
    [InlineData(HeldInstall.Declared, null)]
    [InlineData(HeldInstall.ScopeOnly, "declared held by Holder in AgentConnection's mapping, with no levee_holder policy")]
    [InlineData(HeldInstall.ByHand, "its levee_holder policy isn't the one EnableScopeHolderIsolation writes")]
    [InlineData(HeldInstall.OverAnother, "its policies (levee_scope, widened) aren't one of Levee's isolations")]
    [InlineData(HeldInstall.Undeclared, null)]
    [InlineData(HeldInstall.UndeclaredByHand, "its levee_holder policy isn't the one EnableScopeHolderIsolation writes")]
    public async Task The_start_holds_each_held_table_to_exactly_its_policy(HeldInstall install, string? refusal)
    {
        var table = $"held_start_{install.ToString().ToLowerInvariant()}";
        var declared = install is HeldInstall.Declared or HeldInstall.ScopeOnly or HeldInstall.ByHand or HeldInstall.OverAnother;
        await postgres.ExecuteAsync($"""
            create table {table} ("Id" uuid primary key, "Project" text not null, "Holder" text, "Name" text not null);
            {LeveeSchema.DeclaredIsolation(Model(table, HeldInstall.ScopeOnly))}
            {install switch
            {
                HeldInstall.Declared => LeveeSchema.DeclaredIsolation(Model(table, HeldInstall.Declared)),
                HeldInstall.Undeclared => LeveeSchema.HolderIsolation(table, "Holder"),
                HeldInstall.ByHand or HeldInstall.UndeclaredByHand => $"""
                    create policy levee_holder on {table} as restrictive for all using ("Holder" is null or "Holder" = nullif(levee_holder(), ''))
                      with check ("Holder" is null or "Holder" = nullif(levee_holder(), ''));
                    """,
                HeldInstall.OverAnother => $"""
                    {LeveeSchema.HolderIsolation(table, "Holder")}
                    create policy widened on {table} for select using (true);
                    """,
                _ => "",
            }}
            """);
        var problems = await ProblemsAsync(new HeldStartTable(table, declared ? HeldInstall.Declared : HeldInstall.ScopeOnly));
        await DropAsync(table);

        // Other tests' tables share the database: each case is judged by what's said of its own.
        var held = string.Join(" ", problems.Where(p => p.Contains("held by holder otherwise than Levee holds it", StringComparison.Ordinal)));
        if (refusal is null)
        {
            Assert.DoesNotContain($"{table} (", held, StringComparison.Ordinal);
        }
        else
        {
            Assert.Contains($"{table} ({refusal})", held, StringComparison.Ordinal);
        }
    }

    /// <summary>
    /// A held aggregate's root and its part, the part keyed to the root over its id, scope and holder: where the root's holder
    /// may be null, that key holds a part to no root's holder, though every column of the part's side is never null.
    /// </summary>
    /// <remarks>Where the part's holder is wider than its root's, it's held as its root is all the same.</remarks>
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task A_held_aggregates_root_with_parts_keeps_its_holder_never_null(bool nullable, bool wider)
    {
        var (units, slots) = (nullable, wider) switch
        {
            (true, _) => ("held_units_nullable", "held_slots_nullable"),
            (_, true) => ("held_units_wider", "held_slots_wider"),
            _ => ("held_units", "held_slots"),
        };
        var (unitHolder, slotHolder) = wider ? ("varchar(32)", "varchar(64)") : ("text", "text");
        await postgres.ExecuteAsync($"""
            create table {units} (id uuid primary key, tenant text not null, holder {unitHolder} {(nullable ? "" : "not null")}, unique (id, tenant, holder));
            {LeveeSchema.Isolation(units, "tenant")}
            {LeveeSchema.HolderIsolation(units, "holder")}
            create table {slots} (id uuid primary key, unit_id uuid not null, tenant text not null, holder {slotHolder} not null,
              foreign key (unit_id, tenant, holder) references {units} (id, tenant, holder) on delete cascade);
            {LeveeSchema.Isolation(slots, "tenant")}
            {LeveeSchema.HolderIsolation(slots, "holder")}
            {LeveeSchema.HoldAggregates(Model(new HeldStartTable(units, HeldInstall.ScopeOnly, slots)))}
            """);
        var problems = await ProblemsAsync(new HeldStartTable(units, HeldInstall.ScopeOnly, slots));
        await DropAsync(slots, units);

        var refusal = $"{units} (HeldUnit's aggregate holds parts, and its holder holder may be null";
        Assert.Equal(nullable, problems.Any(p => p.Contains(refusal, StringComparison.Ordinal)));
        // The part is held as its root is, by the key and the policies the start proves of every part.
        Assert.DoesNotContain(problems, p => p.Contains($"{slots}, where HeldUnit's Slots are kept", StringComparison.Ordinal));
        Assert.DoesNotContain(problems, p => p.Contains("aren't held by Levee's triggers", StringComparison.Ordinal) && p.Contains($"{units} (", StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_unit_of_work_sets_the_holder_beside_its_scope()
    {
        const string table = "held_unit";
        await HeldTableAsync(table, LeveeSchema.Isolation(table, "Project"));
        using var host = HostOf(new HeldStartTable(table, HeldInstall.Declared));

        async Task<string> SeenAsync(WorkScope at)
        {
            await using var scope = host.Services.CreateAsyncScope();
            var factory = scope.ServiceProvider.GetRequiredService<IUnitOfWorkFactory>();
            await using var unit = await factory.BeginAsync(at, new SystemPrincipal("probe"), Unwitnessed.Instance, Ct);
            var db = scope.ServiceProvider.GetRequiredService<HeldStartDb>();
            return string.Join(",", await db.Set<AgentConnection>().OrderBy(c => c.Name).Select(c => c.Name).ToListAsync(Ct));
        }

        Assert.Equal("a1,p", await SeenAsync(new WorkScope("acme", ReadOnly: true) { Holder = "agent:1" }));
        Assert.Equal("p", await SeenAsync(new WorkScope("acme", ReadOnly: true)));
        Assert.Equal("a1,a2,p", await SeenAsync(new WorkScope("acme", ReadOnly: true) { EveryHolder = true }));
    }

    private IHost HostOf(HeldStartTable table)
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Services.AddSingleton(table);
        builder.Services.AddDbContext<HeldStartDb>(o => o.UseNpgsql(postgres.App));
        builder.Services.AddLeveeOperations(builder.Configuration);
        builder.Services.AddLeveePostgres<HeldStartDb>();
        builder.Services.AddLeveeOxbow(postgres.JobsSource);
        return builder.Build();
    }

    private async Task<IReadOnlyList<string>> ProblemsAsync(HeldStartTable table)
    {
        using var host = HostOf(table);
        await using var scope = host.Services.CreateAsyncScope();
        return await ActivatorUtilities.CreateInstance<PostgresUnitOfWorkFactory<HeldStartDb>>(scope.ServiceProvider).ProblemsAtStartAsync(Ct);
    }

    // A Host's context's, so every model here shares the Hosts' one internal provider of EF's: a process makes only so many.
    private Microsoft.EntityFrameworkCore.Metadata.IModel Model(HeldStartTable table)
    {
        using var host = HostOf(table);
        using var scope = host.Services.CreateScope();
        return scope.ServiceProvider.GetRequiredService<HeldStartDb>().Model;
    }

    private Microsoft.EntityFrameworkCore.Metadata.IModel Model(string table, HeldInstall install) => Model(new HeldStartTable(table, install));

    /// <summary>Drops what a test left that the start refuses, so no other test's Host in this database is refused it.</summary>
    private Task DropAsync(params string[] tables) => postgres.ExecuteAsync(string.Join("\n", tables.Select(t => $"drop table if exists {t} cascade;")));
}

public enum HeldInstall
{
    Declared,
    ScopeOnly,
    ByHand,
    OverAnother,
    Undeclared,
    UndeclaredByHand,
}

internal sealed class AgentConnection
{
    public Guid Id { get; private set; }
    public string Project { get; private set; } = "";
    public string? Holder { get; private set; }
    public string Name { get; private set; } = "";
}

public sealed class HeldUnit : IAggregateRoot
{
    public Guid Id { get; private set; }

    public string Tenant { get; private set; } = "";

    public string? Holder { get; private set; }

    public List<HeldSlot> Slots { get; private set; } = [];
}

public sealed class HeldSlot
{
    public Guid Id { get; private set; }

    public Guid UnitId { get; private set; }

    public string Tenant { get; private set; } = "";

    public string Holder { get; private set; } = "";
}

/// <param name="Slots">The table of a held aggregate's parts, where <paramref name="Name"/> is its root's.</param>
internal sealed record HeldStartTable(string Name, HeldInstall Install, string? Slots = null);

/// <summary>
/// One model per table its test names, declaring its holder or its scope alone, or a held aggregate's two. One context type for
/// them all: each type is an internal provider of EF's own, and a test process may make only so many.
/// </summary>
internal sealed class HeldStartDb(DbContextOptions<HeldStartDb> options, HeldStartTable table) : DbContext(options)
{
    protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder) =>
        optionsBuilder.ReplaceService<Microsoft.EntityFrameworkCore.Infrastructure.IModelCacheKeyFactory, TableKeyed>();

    public HeldStartTable Table => table;

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder) => configurationBuilder.AddLeveeConventions();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        if (table.Slots is { } slots)
        {
            modelBuilder.AddLeveeAudit();
            modelBuilder.Entity<HeldUnit>(e =>
            {
                e.ToTable(table.Name);
                e.Property(u => u.Id).HasColumnName("id");
                e.Property(u => u.Tenant).HasColumnName("tenant");
                e.Property(u => u.Holder).HasColumnName("holder");
                e.HasMany(u => u.Slots).WithOne().HasForeignKey(s => s.UnitId).IsRequired();
            });
            modelBuilder.Entity<HeldSlot>(e =>
            {
                e.ToTable(slots);
                e.Property(s => s.Id).HasColumnName("id");
                e.Property(s => s.UnitId).HasColumnName("unit_id");
                e.Property(s => s.Tenant).HasColumnName("tenant");
                e.Property(s => s.Holder).HasColumnName("holder");
            });
            return;
        }
        modelBuilder.Entity<AgentConnection>(e =>
        {
            e.ToTable(table.Name);
            e.HasKey(c => c.Id);
            e.HasScopeIsolation(c => c.Project);
            if (table.Install == HeldInstall.Declared)
            {
                e.HasScopeHolderIsolation(c => c.Holder);
            }
        });
    }

    private sealed class TableKeyed : Microsoft.EntityFrameworkCore.Infrastructure.IModelCacheKeyFactory
    {
        public object Create(DbContext context, bool designTime) => (context.GetType(), ((HeldStartDb)context).Table, designTime);
    }
}
