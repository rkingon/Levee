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

        Assert.Contains("isn't under one scope's isolation alone", refused.MessageText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_partition_whose_only_row_is_held_is_taken_and_the_probe_leaves_its_callers_reach_as_it_was()
    {
        await HeldTableAsync("held_founding", LeveeSchema.Isolation("held_founding", "Project"));
        await postgres.ExecuteAsync("""insert into held_founding ("Project", "Holder", "Name") values ('newco', 'agent:9', 'only')""");

        var probed = await postgres.TextAsync("""
            select set_config('levee.holders', 'mine', true) || ',' || levee_partition_written('newco')::text || ',' || current_setting('levee.holders', true)
            """);

        Assert.Equal("mine,true,mine", probed);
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
        var builder = Host.CreateApplicationBuilder();
        builder.Services.AddSingleton(new HeldStartTable(table, declared ? HeldInstall.Declared : HeldInstall.ScopeOnly));
        builder.Services.AddDbContext<HeldStartDb>(o => o.UseNpgsql(postgres.App));
        builder.Services.AddLeveeOperations(builder.Configuration);
        builder.Services.AddLeveePostgres<HeldStartDb>();
        builder.Services.AddLeveeOxbow(postgres.JobsSource);
        using var host = builder.Build();
        await using var scope = host.Services.CreateAsyncScope();

        var problems = await ActivatorUtilities.CreateInstance<PostgresUnitOfWorkFactory<HeldStartDb>>(scope.ServiceProvider).ProblemsAtStartAsync(Ct);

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

    [Fact]
    public async Task The_unit_of_work_sets_the_holder_beside_its_scope()
    {
        const string table = "held_unit";
        await HeldTableAsync(table, LeveeSchema.Isolation(table, "Project"));
        var builder = Host.CreateApplicationBuilder();
        builder.Services.AddSingleton(new HeldStartTable(table, HeldInstall.Declared));
        builder.Services.AddDbContext<HeldStartDb>(o => o.UseNpgsql(postgres.App));
        builder.Services.AddLeveeOperations(builder.Configuration);
        builder.Services.AddLeveePostgres<HeldStartDb>();
        builder.Services.AddLeveeOxbow(postgres.JobsSource);
        using var host = builder.Build();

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

    private static Microsoft.EntityFrameworkCore.Metadata.IModel Model(string table, HeldInstall install)
    {
        using var db = new HeldStartDb(new DbContextOptionsBuilder<HeldStartDb>().UseNpgsql().Options, new HeldStartTable(table, install));
        return db.Model;
    }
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

internal sealed record HeldStartTable(string Name, HeldInstall Install);

/// <summary>One model per table its test names, declaring its holder or its scope alone.</summary>
internal sealed class HeldStartDb(DbContextOptions<HeldStartDb> options, HeldStartTable table) : DbContext(options)
{
    protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder) =>
        optionsBuilder.ReplaceService<Microsoft.EntityFrameworkCore.Infrastructure.IModelCacheKeyFactory, TableKeyed>();

    public HeldStartTable Table => table;

    protected override void OnModelCreating(ModelBuilder modelBuilder) =>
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

    private sealed class TableKeyed : Microsoft.EntityFrameworkCore.Infrastructure.IModelCacheKeyFactory
    {
        public object Create(DbContext context, bool designTime) => (context.GetType(), ((HeldStartDb)context).Table, designTime);
    }
}
