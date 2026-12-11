using Levee.EntityFrameworkCore;
using Levee.Generated;
using Microsoft.EntityFrameworkCore;
using Levee.Oxbow;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Sample.Contracts;
using Npgsql;
using Sample.Adapters;
using Sample.Domain;

namespace Levee.IntegrationTests;

/// <summary>Writes past the unit of work, held by the aggregate's triggers as the runtime role makes them.</summary>
public sealed class HeldAggregateTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private IHost Build()
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration["Sample:BannedWords"] = "none";
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(postgres.App));
        builder.Services.AddDbContext<SampleDbContext>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));
        builder.Services.AddLeveeOperations(builder.Configuration);
        builder.Services.AddLeveePostgres<SampleDbContext>();
        builder.Services.AddLeveeOxbow(postgres.JobsSource);
        builder.Services.AddSingleton<IAccessPolicy, TenantAccess>();
        return builder.Build();
    }

    private Task<string> VersionAsync(Guid team) => postgres.TextAsync("select xmin::text from teams where id = $1", team);

    private static (string Tenant, Member Member) NewTenant()
    {
        var tenant = $"t{Guid.CreateVersion7():N}";
        return (tenant, new Member($"ada@{tenant}", tenant));
    }

    private static async Task<(Guid Team, Guid[] Members)> TeamAsync(Dispatcher dispatcher, string tenant, Member caller, int members)
    {
        var team = Guid.CreateVersion7();
        Assert.True((await dispatcher.SendAsync(new FormTeam(team, tenant, "crew"), caller, Ct)).IsSuccess);
        var ids = new Guid[members];
        for (var i = 0; i < members; i++)
        {
            ids[i] = Guid.CreateVersion7();
            Assert.True((await dispatcher.SendAsync(new AddMember(team, tenant, ids[i], $"m{i}@example.com"), caller, Ct)).IsSuccess);
        }
        return (team, ids);
    }

    /// <summary>A write of the app's own role, in the scope's own transaction, as raw SQL in an adapter would run: the rows it changed.</summary>
    private async Task<int> AsAppAsync(string tenant, string sql)
    {
        await using var db = new NpgsqlConnection(postgres.App);
        await db.OpenAsync(Ct);
        await using var tx = await db.BeginTransactionAsync(Ct);
        await using (var scope = new NpgsqlCommand("select set_config('levee.scope', $1, true)", db, tx) { Parameters = { new() { Value = tenant } } })
        {
            await scope.ExecuteNonQueryAsync(Ct);
        }
        await using var write = new NpgsqlCommand(sql, db, tx);
        var rows = await write.ExecuteNonQueryAsync(Ct);
        await tx.CommitAsync(Ct);
        return rows;
    }

    [Theory]
    [InlineData("insert")]
    [InlineData("update")]
    [InlineData("delete")]
    public async Task A_raw_write_of_a_child_moves_its_roots_version_so_an_edit_held_to_the_one_before_is_stale(string write)
    {
        using var host = Build();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (tenant, ada) = NewTenant();
        var (team, members) = await TeamAsync(dispatcher, tenant, ada, 1);
        var before = await VersionAsync(team);

        Assert.Equal(1, await AsAppAsync(tenant, write switch
        {
            "insert" => $"insert into team_members (id, team_id, tenant, email, rank) values ('{Guid.CreateVersion7()}', '{team}', '{tenant}', 'raw@example.com', 'member')",
            "update" => $"update team_members set email = 'raw@example.com' where id = '{members[0]}'",
            _ => $"delete from team_members where id = '{members[0]}'",
        }));
        var promoted = await dispatcher.SendAsync(new PromoteVersioned(tenant, team, members[0], uint.Parse(before, System.Globalization.CultureInfo.InvariantCulture)), ada, Ct);

        Assert.NotEqual(before, await VersionAsync(team));
        Assert.Equal(LeveeErrors.Stale, promoted.Error?.Code);
    }

    [Theory]
    [InlineData("when (false)")]
    [InlineData("of name")]
    public async Task A_roots_trigger_narrowed_by_a_condition_or_its_columns_is_held_as_missing(string narrowed)
    {
        if (await postgres.CountAsync("select count(*) from pg_class where oid = to_regclass('public.quiet_roots')") == 0)
        {
            await postgres.ExecuteAsync($"""
                create table quiet_roots (id uuid primary key, tenant text not null, name text not null);
                {LeveeSchema.Isolation("quiet_roots", "tenant")}
                """);
        }
        // Apart, after the table's own hold: Levee's trigger made again, but narrowed.
        await postgres.ExecuteAsync($"""
            drop trigger if exists levee_aggregate_root on quiet_roots;
            create trigger levee_aggregate_root before insert or update {(narrowed.StartsWith("of", StringComparison.Ordinal) ? narrowed + " " : "")}or delete on quiet_roots
              for each row {(narrowed.StartsWith("when", StringComparison.Ordinal) ? narrowed + " " : "")}execute function levee_aggregate_root_written('id');
            """);
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration["Sample:BannedWords"] = "none";
        builder.Services.AddDbContext<QuietRootsDb>(o => o.UseNpgsql(postgres.App));
        builder.Services.AddLeveeOperations(builder.Configuration);
        builder.Services.AddLeveePostgres<QuietRootsDb>();
        builder.Services.AddLeveeOxbow(postgres.JobsSource);
        using var host = builder.Build();
        await using var scope = host.Services.CreateAsyncScope();

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => scope.ServiceProvider.GetRequiredService<IUnitOfWorkFactory>()
            .BeginAsync(new WorkScope("acme", ReadOnly: true), new SystemPrincipal("test"), Unwitnessed.Instance, Ct));

        Assert.Contains("quiet_roots (levee_aggregate_root)", refused.Message, StringComparison.Ordinal);
        Assert.Contains("Fix: migrationBuilder.UpgradeLeveeSchema() then migrationBuilder.HoldAggregates<QuietRootsDb>()", refused.Message, StringComparison.Ordinal);
    }

    /// <summary>The refusal's fix names the schema Levee is in, and run as it says there, the Host starts.</summary>
    [Fact]
    public async Task An_unheld_aggregate_in_a_named_schema_is_given_that_schemas_fix_and_starts_once_it_runs()
    {
        await postgres.ExecuteAsync($"""
            create role held_named_app login password 'held';
            create schema held_named;
            {LeveeSchema.Create("held_named")}
            create table held_named.quiet_roots (id uuid primary key, tenant text not null, name text not null);
            {LeveeSchema.Isolation("held_named.quiet_roots", "tenant", schema: "held_named")}
            {LeveeSchema.Grants("held_named_app", "held_named")}
            """);
        var login = new NpgsqlConnectionStringBuilder(postgres.App) { Username = "held_named_app", Password = "held" }.ConnectionString;
        async Task BeginAsync()
        {
            var builder = Host.CreateApplicationBuilder();
            builder.Services.AddDbContext<NamedQuietRootsDb>(o => o.UseNpgsql(login));
            builder.Services.AddLeveeOperations(builder.Configuration);
            builder.Services.AddLeveePostgres<NamedQuietRootsDb>();
            using var host = builder.Build();
            await using var scope = host.Services.CreateAsyncScope();
            await using var unit = await scope.ServiceProvider.GetRequiredService<IUnitOfWorkFactory>()
                .BeginAsync(new WorkScope("acme", ReadOnly: true), new SystemPrincipal("test"), Unwitnessed.Instance, Ct);
        }

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(BeginAsync);
        Assert.Contains("Fix: migrationBuilder.UpgradeLeveeSchema(\"held_named\") then migrationBuilder.HoldAggregates<NamedQuietRootsDb>(\"held_named\")",
            refused.Message, StringComparison.Ordinal);
        Assert.Contains("dotnet levee db grants <app-role> --schema held_named", refused.Message, StringComparison.Ordinal);

        await using (var db = new NamedQuietRootsDb(new DbContextOptionsBuilder<NamedQuietRootsDb>().UseNpgsql(login).Options))
        {
            await postgres.ExecuteAsync(LeveeSchema.Upgrade("held_named") + LeveeSchema.HoldAggregates(db.Model, "held_named")
                + LeveeSchema.Grants("held_named_app", "held_named"));
        }
        await BeginAsync();
    }

    [Fact]
    public async Task A_raw_write_moving_a_child_to_another_root_is_refused()
    {
        using var host = Build();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (tenant, ada) = NewTenant();
        var (team, members) = await TeamAsync(dispatcher, tenant, ada, 1);
        var (other, _) = await TeamAsync(dispatcher, tenant, ada, 0);

        var moved = await Assert.ThrowsAsync<PostgresException>(() => AsAppAsync(tenant, $"update team_members set team_id = '{other}' where id = '{members[0]}'"));

        Assert.Equal(LeveeSchema.AggregateBeyondState, moved.SqlState);
        Assert.Equal(1, await postgres.CountAsync("select count(*) from team_members where team_id = $1", team));
    }

    [Fact]
    public async Task A_raw_write_giving_a_child_another_key_and_root_is_refused()
    {
        using var host = Build();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (tenant, ada) = NewTenant();
        var (team, members) = await TeamAsync(dispatcher, tenant, ada, 1);
        var (other, _) = await TeamAsync(dispatcher, tenant, ada, 0);

        var moved = await Assert.ThrowsAsync<PostgresException>(() => AsAppAsync(tenant,
            $"update team_members set id = '{Guid.CreateVersion7()}', team_id = '{other}' where id = '{members[0]}'"));

        Assert.Equal(LeveeSchema.AggregateBeyondState, moved.SqlState);
        Assert.Equal(1, await postgres.CountAsync("select count(*) from team_members where team_id = $1", team));
    }

    [Fact]
    public async Task A_raw_child_write_whose_roots_write_a_trigger_drops_is_refused()
    {
        using var host = Build();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (tenant, ada) = NewTenant();
        var (team, members) = await TeamAsync(dispatcher, tenant, ada, 1);
        await postgres.ExecuteAsync("create trigger teams_unchanged before update on teams for each row execute function suppress_redundant_updates_trigger()");
        try
        {
            var dropped = await Assert.ThrowsAsync<PostgresException>(() => AsAppAsync(tenant, $"update team_members set email = 'raw@example.com' where id = '{members[0]}'"));

            Assert.Equal(LeveeSchema.AggregateBeyondState, dropped.SqlState);
        }
        finally
        {
            await postgres.ExecuteAsync("drop trigger teams_unchanged on teams");
        }
    }

    [Fact]
    public async Task A_set_based_update_of_the_named_root_is_held_to_its_callers_version()
    {
        using var host = Build();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (tenant, ada) = NewTenant();
        var (team, _) = await TeamAsync(dispatcher, tenant, ada, 0);
        var seen = uint.Parse(await VersionAsync(team), System.Globalization.CultureInfo.InvariantCulture);
        Assert.Equal(1, await AsAppAsync(tenant, $"update teams set name = 'theirs' where id = '{team}'"));

        var stale = await dispatcher.SendAsync(new RenameSetBased(tenant, team, seen, "mine"), ada, Ct);
        var current = await dispatcher.SendAsync(new RenameSetBased(tenant, team, uint.Parse(await VersionAsync(team), System.Globalization.CultureInfo.InvariantCulture), "mine"), ada, Ct);

        Assert.Equal(LeveeErrors.Stale, stale.Error?.Code);
        Assert.True(current.IsSuccess, current.Error?.Message);
        Assert.Equal("mine", await postgres.TextAsync("select name from teams where id = $1", team));
    }

    [Fact]
    public async Task A_versioned_operation_writing_another_aggregate_past_the_unit_of_work_is_refused_and_an_unversioned_one_writes_several()
    {
        using var host = Build();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (tenant, ada) = NewTenant();
        var (team, _) = await TeamAsync(dispatcher, tenant, ada, 0);
        var (other, _) = await TeamAsync(dispatcher, tenant, ada, 0);
        var seen = uint.Parse(await VersionAsync(team), System.Globalization.CultureInfo.InvariantCulture);

        var root = await dispatcher.SendAsync(new RawVersioned(tenant, team, seen, $"update teams set name = 'beside' where id = '{other}'"), ada, Ct);
        var child = await dispatcher.SendAsync(new RawVersioned(tenant, team, seen,
            $"insert into team_members (id, team_id, tenant, email, rank) values ('{Guid.CreateVersion7()}', '{other}', '{tenant}', 'raw@example.com', 'member')"), ada, Ct);
        var created = await dispatcher.SendAsync(new RawVersioned(tenant, team, seen,
            $"insert into teams (id, tenant, name) values ('{Guid.CreateVersion7()}', '{tenant}', 'new')"), ada, Ct);
        var several = await dispatcher.SendAsync(new RawUnversioned(tenant, $"update teams set name = 'both' where id in ('{team}', '{other}')"), ada, Ct);

        Assert.Equal((ErrorKind.Internal, false), (root.Error?.Kind, root.Error?.Transient));
        Assert.Equal(ErrorKind.Internal, child.Error?.Kind);
        Assert.Equal(ErrorKind.Internal, created.Error?.Kind);
        Assert.True(several.IsSuccess, several.Error?.Message);
        Assert.Equal(2, await postgres.CountAsync("select count(*) from teams where name = 'both' and tenant = $1", tenant));
    }

    [Fact]
    public async Task A_raw_child_write_after_a_flush_moves_the_version_the_flush_answered()
    {
        using var host = Build();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (tenant, ada) = NewTenant();
        var (team, members) = await TeamAsync(dispatcher, tenant, ada, 1);

        var answered = await dispatcher.SendAsync(new RenameThenRaw(tenant, team, $"update team_members set email = 'raw@example.com' where id = '{members[0]}'"), ada, Ct);

        Assert.True(answered.IsSuccess, answered.Error?.Message);
        Assert.NotEqual(answered.Value.ToString(System.Globalization.CultureInfo.InvariantCulture), await VersionAsync(team));
    }
}

/// <summary>A team renamed set-based, past the unit of work, held to the version its caller saw.</summary>
[Operation("probe.team_rename_set_based", "member", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record RenameSetBased(string Tenant, Guid Team, uint Version, string Name) : IOperation<Unit>, IScopedOperation, IVersionedOperation<TeamId>
{
    string IScopedOperation.ScopeKey => Tenant;

    uint IVersionedOperation.ExpectedVersion => Version;

    TeamId IVersionedOperation<TeamId>.RootId => new(Team);
}

/// <summary>Raw SQL of a versioned operation of a team's.</summary>
[Operation("probe.team_raw_versioned", "member", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record RawVersioned(string Tenant, Guid Team, uint Version, string Sql) : IOperation<Unit>, IScopedOperation, IVersionedOperation<TeamId>
{
    string IScopedOperation.ScopeKey => Tenant;

    uint IVersionedOperation.ExpectedVersion => Version;

    TeamId IVersionedOperation<TeamId>.RootId => new(Team);
}

[Operation("probe.team_raw", "member", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record RawUnversioned(string Tenant, string Sql) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

/// <summary>Renames a team, flushes, answers the version the flush left, then writes a member raw.</summary>
[Operation("probe.team_rename_then_raw", "member", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record RenameThenRaw(string Tenant, Guid Team, string Sql) : IOperation<uint>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

public interface IRawTeams : IRepository<Team>
{
    Task<int> RunAsync(string sql, CancellationToken ct);

    Task<int> RenameAsync(TeamId team, string name, CancellationToken ct);

    Task<Team> FindAsync(TeamId team, CancellationToken ct);
}

[Adapter]
internal sealed class EfRawTeams(SampleDbContext db) : IRawTeams
{
    public Task<int> RunAsync(string sql, CancellationToken ct) => db.Database.ExecuteSqlRawAsync(sql, ct);

    public Task<int> RenameAsync(TeamId team, string name, CancellationToken ct) =>
        db.Set<Team>().Where(t => t.Id == team).ExecuteUpdateAsync(s => s.SetProperty(t => t.Name, name), ct);

    public async Task<Team> FindAsync(TeamId team, CancellationToken ct) => await db.Set<Team>().SingleAsync(t => t.Id == team, ct);
}

internal sealed class RenameSetBasedHandler(IRawTeams teams) : IOperationHandler<RenameSetBased, Unit>
{
    public async Task<Result<Unit>> HandleAsync(RenameSetBased operation, OperationContext context, CancellationToken ct)
    {
        await teams.RenameAsync(new TeamId(operation.Team), operation.Name, ct);
        return Unit.Value;
    }
}

internal sealed class RawVersionedHandler(IRawTeams teams) : IOperationHandler<RawVersioned, Unit>
{
    public async Task<Result<Unit>> HandleAsync(RawVersioned operation, OperationContext context, CancellationToken ct)
    {
        await teams.RunAsync(operation.Sql, ct);
        return Unit.Value;
    }
}

internal sealed class RawUnversionedHandler(IRawTeams teams) : IOperationHandler<RawUnversioned, Unit>
{
    public async Task<Result<Unit>> HandleAsync(RawUnversioned operation, OperationContext context, CancellationToken ct)
    {
        await teams.RunAsync(operation.Sql, ct);
        return Unit.Value;
    }
}

internal sealed class RenameThenRawHandler(IRawTeams teams, IFlush flush) : IOperationHandler<RenameThenRaw, uint>
{
    public async Task<Result<uint>> HandleAsync(RenameThenRaw operation, OperationContext context, CancellationToken ct)
    {
        var team = await teams.FindAsync(new TeamId(operation.Team), ct);
        team.Rename($"{team.Name}!");
        await flush.FlushAsync(ct);
        var version = team.Version;
        await teams.RunAsync(operation.Sql, ct);
        return version;
    }
}

public sealed class QuietRoot : IAggregateRoot
{
    public Guid Id { get; private set; }

    public string Tenant { get; private set; } = "";

    public string Name { get; private set; } = "";
}

internal sealed class NamedQuietRootsDb(DbContextOptions<NamedQuietRootsDb> options) : DbContext(options)
{
    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder) => configurationBuilder.AddLeveeConventions();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.AddLeveeAudit("held_named");
        modelBuilder.Entity<QuietRoot>(e =>
        {
            e.ToTable("quiet_roots", "held_named");
            e.Property(r => r.Id).HasColumnName("id");
            e.Property(r => r.Tenant).HasColumnName("tenant");
            e.Property(r => r.Name).HasColumnName("name");
        });
    }
}

internal sealed class QuietRootsDb(DbContextOptions<QuietRootsDb> options) : DbContext(options)
{
    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder) => configurationBuilder.AddLeveeConventions();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.AddLeveeAudit();
        modelBuilder.Entity<QuietRoot>(e =>
        {
            e.ToTable("quiet_roots");
            e.Property(r => r.Id).HasColumnName("id");
            e.Property(r => r.Tenant).HasColumnName("tenant");
            e.Property(r => r.Name).HasColumnName("name");
        });
    }
}
