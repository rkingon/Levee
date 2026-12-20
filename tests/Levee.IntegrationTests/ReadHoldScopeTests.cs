using Levee.Cases;
using Levee.EntityFrameworkCore;
using Levee.Generated;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;
using Sample.Domain;

namespace Levee.IntegrationTests;

/// <summary>
/// A write held to a root its scope may read but not write (shared across scopes, a parent's rows), as the app's role runs
/// it: Postgres holds <c>for share</c> to the row's update policy, so the hold is a bug of the operation's, not a stale root.
/// </summary>
public sealed class ReadHoldScopeTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private const string Acme = "acme";
    private const string Rocket = "rocket";

    private static readonly Member Ada = new($"ada@{Rocket}", Rocket);

    private static readonly SystemPrincipal Platform = new("read-hold");

    private sealed record Database(string Owner, string App);

    /// <summary>A database of the test's own, since a schema has one hierarchy of parents.</summary>
    private async Task<Database> DatabaseAsync()
    {
        var name = $"read_hold_{Guid.CreateVersion7():N}";
        var app = await postgres.DatabaseAsync(name);
        var owner = new NpgsqlConnectionStringBuilder(postgres.Owner) { Database = name }.ConnectionString;
        await OwnerAsync(owner, $"""
            create table projects (id text primary key, organization_id text not null);
            {LeveeSchema.ParentIsolation("projects", "organization_id")}
            {LeveeSchema.ScopeParents("projects", "id", "organization_id")}
            create table held_catalogues (id uuid primary key, name text not null);
            {LeveeSchema.Shared("held_catalogues")}
            create table held_charters (id uuid primary key, organization_id text not null, name text not null);
            {LeveeSchema.ParentIsolation("held_charters", "organization_id")}
            create table held_marks (id uuid primary key, tenant text not null);
            {LeveeSchema.Isolation("held_marks", "tenant")}
            {PostgresFixture.Held<HeldRootsDb>()}
            {LeveeSchema.Grants("app")}
            insert into projects values ('{Rocket}', '{Acme}');
            """);
        return new(owner, app);
    }

    /// <summary>As the owner, across every scope: row-level security binds the owner too.</summary>
    private static async Task<string> OwnerAsync(string owner, string sql)
    {
        await using var connection = new NpgsqlConnection(owner);
        await connection.OpenAsync(Ct);
        await using var transaction = await connection.BeginTransactionAsync(Ct);
        await using (var platform = new NpgsqlCommand("select set_config('levee.platform', 'on', true)", connection, transaction))
        {
            await platform.ExecuteNonQueryAsync(Ct);
        }
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        var value = await command.ExecuteScalarAsync(Ct);
        await transaction.CommitAsync(Ct);
        return value?.ToString() ?? "";
    }

    private IHost Build(Database db, Logs? logs = null)
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration["Sample:BannedWords"] = "none";
        if (logs is not null)
        {
            builder.Logging.AddProvider(logs);
        }
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(db.App));
        // Levee's own queries name what they read in a determined order: a query EF warns may pick any row fails here instead.
        builder.Services.AddDbContext<HeldRootsDb>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>())
            .ConfigureWarnings(w => w.Throw(Microsoft.EntityFrameworkCore.Diagnostics.CoreEventId.FirstWithoutOrderByAndFilterWarning)));
        builder.Services.AddLeveeOperations(builder.Configuration);
        builder.Services.AddLeveePostgres<HeldRootsDb>();
        builder.Services.AddSingleton<IAccessPolicy, TenantAccess>();
        return builder.Build();
    }

    /// <summary>A catalogue every scope reads, and a charter of the organization the tenant's project is under, with each one's version.</summary>
    private static async Task<(Guid Catalogue, uint CatalogueAt, Guid Charter, uint CharterAt)> RootsAsync(Database db)
    {
        var (catalogue, charter) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        await OwnerAsync(db.Owner, $"""
            insert into held_catalogues values ('{catalogue}', 'spring');
            insert into held_charters values ('{charter}', '{Acme}', 'founding');
            """);
        uint At(string version) => uint.Parse(version, System.Globalization.CultureInfo.InvariantCulture);
        return (catalogue, At(await OwnerAsync(db.Owner, $"select xmin::text from held_catalogues where id = '{catalogue}'")),
            charter, At(await OwnerAsync(db.Owner, $"select xmin::text from held_charters where id = '{charter}'")));
    }

    private static async Task<long> MarksAsync(Database db, Guid mark) =>
        long.Parse(await OwnerAsync(db.Owner, $"select count(*) from held_marks where id = '{mark}'"), System.Globalization.CultureInfo.InvariantCulture);

    [Theory]
    [InlineData("catalogue", "HoldCatalogue", "HeldCatalogue", "held_catalogues")]
    [InlineData("charter", "HoldCharter", "HeldCharter", "held_charters")]
    public async Task A_tenants_write_held_to_a_root_it_may_only_read_fails_internal_saying_why(string root, string operation, string type, string table)
    {
        var db = await DatabaseAsync();
        var logs = new Logs();
        using var host = Build(db, logs);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (catalogue, catalogueAt, charter, charterAt) = await RootsAsync(db);
        var mark = Guid.CreateVersion7();

        Task<Result<Unit>> HoldAsync() => root == "catalogue"
            ? dispatcher.SendAsync(new HoldCatalogue(Rocket, catalogue, catalogueAt, mark), Ada, Ct)
            : dispatcher.SendAsync(new HoldCharter(Rocket, charter, charterAt, mark), Ada, Ct);

        // Every call meets it: not stale, which a fresh read would pass, and not worth trying again.
        AggregateCases.Answered("read-unwritable", await HoldAsync());
        AggregateCases.Retried("read-unwritable", await HoldAsync());
        var said = AggregateChecks.ReadHoldUnwritable.Format(operation, type, table);
        Assert.Contains(logs.Entries, e => e.Exception?.Message == said);
        Assert.Contains($"Fix: hold the derived write from an operation that may write {type}", said, StringComparison.Ordinal);
        Assert.Equal(0, await MarksAsync(db, mark));
    }

    [Theory]
    [InlineData("catalogue")]
    [InlineData("charter")]
    public async Task A_platform_write_held_to_the_same_root_commits(string root)
    {
        var db = await DatabaseAsync();
        using var host = Build(db);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (catalogue, catalogueAt, charter, charterAt) = await RootsAsync(db);
        var mark = Guid.CreateVersion7();

        var held = root == "catalogue"
            ? await dispatcher.SendAsync(new HoldCataloguePlatform(Rocket, catalogue, catalogueAt, mark), Platform, Ct)
            : await dispatcher.SendAsync(new HoldCharterPlatform(Rocket, charter, charterAt, mark), Platform, Ct);

        Assert.True(held.IsSuccess, held.Error?.Message);
        Assert.Equal(1, await MarksAsync(db, mark));
    }

    [Fact]
    public async Task A_platform_write_held_to_a_shared_root_that_moved_is_still_stale()
    {
        var db = await DatabaseAsync();
        using var host = Build(db);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (catalogue, catalogueAt, _, _) = await RootsAsync(db);
        await OwnerAsync(db.Owner, $"update held_catalogues set name = 'summer' where id = '{catalogue}'");
        var mark = Guid.CreateVersion7();

        var refused = await dispatcher.SendAsync(new HoldCataloguePlatform(Rocket, catalogue, catalogueAt, mark), Platform, Ct);

        Assert.Equal((ErrorKind.Conflict, LeveeErrors.Stale), (refused.Error!.Kind, refused.Error.Code));
        Assert.Equal(0, await MarksAsync(db, mark));
    }

    [Fact]
    public async Task A_tenants_write_held_to_a_shared_or_parents_root_is_refused_at_start()
    {
        var db = await DatabaseAsync();
        using var host = Build(db);

        var failure = await Record.ExceptionAsync(() => host.StartAsync(Ct));

        var message = failure?.ToString() ?? "";
        Assert.Contains(AggregateChecks.ReadHoldShared.Format("HoldCatalogue", "HeldCatalogue", "held_catalogues", "shared across scopes"), message, StringComparison.Ordinal);
        Assert.Contains(AggregateChecks.ReadHoldShared.Format("HoldCharter", "HeldCharter", "held_charters", "a parent's rows"), message, StringComparison.Ordinal);
        // A platform operation may write either, so its hold is taken.
        Assert.DoesNotContain("HoldCataloguePlatform", message, StringComparison.Ordinal);
        Assert.DoesNotContain("HoldCharterPlatform", message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_tenants_write_held_to_a_root_its_partition_only_reads_is_refused_at_start()
    {
        var db = await DatabaseAsync();
        await OwnerAsync(db.Owner, LeveeSchema.PartitionReadOnly("held_catalogues", "name"));
        using var host = Build(db);

        var failure = await Record.ExceptionAsync(() => host.StartAsync(Ct));

        var message = failure?.ToString() ?? "";
        Assert.Contains(AggregateChecks.ReadHoldShared.Format("HoldCatalogue", "HeldCatalogue", "held_catalogues", "read-only to its partition"), message, StringComparison.Ordinal);
        Assert.DoesNotContain("HoldCataloguePlatform", message, StringComparison.Ordinal);
    }
}

// Keyed as the sample's roots are (a Guid, a TeamId), so the shared catalog's operations each find one root by their id in
// every context a test starts.

/// <summary>A catalogue every scope reads and only the platform writes.</summary>
public sealed class HeldCatalogue : IAggregateRoot
{
    public Guid Id { get; private set; }

    public string Name { get; private set; } = "";
}

/// <summary>An organization's charter, read by every project under it, written by the platform alone.</summary>
public sealed class HeldCharter : IAggregateRoot
{
    public TeamId Id { get; private set; }

    public string OrganizationId { get; private set; } = "";

    public string Name { get; private set; } = "";
}

internal sealed class HeldRootsDb(DbContextOptions<HeldRootsDb> options) : DbContext(options)
{
    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder) => configurationBuilder.AddLeveeConventions();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<HeldCatalogue>(e =>
        {
            e.ToTable("held_catalogues");
            e.Property(c => c.Id).HasColumnName("id");
            e.Property(c => c.Name).HasColumnName("name");
        });
        modelBuilder.Entity<HeldCharter>(e =>
        {
            e.ToTable("held_charters");
            e.Property(c => c.Id).HasColumnName("id").HasConversion(id => id.Value, value => new TeamId(value));
            e.Property(c => c.OrganizationId).HasColumnName("organization_id");
            e.Property(c => c.Name).HasColumnName("name");
        });
    }
}

/// <summary>A mark in the tenant's scope, held to the version of the catalogue it was derived from.</summary>
[Operation("probe.hold_catalogue", "member", Effects = Effects.Write, Idempotency = Idempotency.Idempotent, Internal = true)]
public sealed record HoldCatalogue(string Tenant, Guid Catalogue, uint Version, Guid Mark)
    : IOperation<Unit>, IScopedOperation, IReadVersionedOperation<Guid>
{
    string IScopedOperation.ScopeKey => Tenant;

    Guid IReadVersionedOperation<Guid>.ReadRootId => Catalogue;

    uint IReadVersionedOperation<Guid>.ReadVersion => Version;
}

/// <summary>The same, as the platform, which may write the catalogue.</summary>
[Operation("probe.hold_catalogue_platform", "platform", Effects = Effects.Write, Idempotency = Idempotency.Idempotent, Internal = true, Platform = true)]
public sealed record HoldCataloguePlatform(string Tenant, Guid Catalogue, uint Version, Guid Mark) : IOperation<Unit>, IReadVersionedOperation<Guid>
{
    Guid IReadVersionedOperation<Guid>.ReadRootId => Catalogue;

    uint IReadVersionedOperation<Guid>.ReadVersion => Version;
}

/// <summary>A mark in the tenant's scope, held to the version of its organization's charter.</summary>
[Operation("probe.hold_charter", "member", Effects = Effects.Write, Idempotency = Idempotency.Idempotent, Internal = true)]
public sealed record HoldCharter(string Tenant, Guid Charter, uint Version, Guid Mark)
    : IOperation<Unit>, IScopedOperation, IReadVersionedOperation<TeamId>
{
    string IScopedOperation.ScopeKey => Tenant;

    TeamId IReadVersionedOperation<TeamId>.ReadRootId => new(Charter);

    uint IReadVersionedOperation<TeamId>.ReadVersion => Version;
}

[Operation("probe.hold_charter_platform", "platform", Effects = Effects.Write, Idempotency = Idempotency.Idempotent, Internal = true, Platform = true)]
public sealed record HoldCharterPlatform(string Tenant, Guid Charter, uint Version, Guid Mark) : IOperation<Unit>, IReadVersionedOperation<TeamId>
{
    TeamId IReadVersionedOperation<TeamId>.ReadRootId => new(Charter);

    uint IReadVersionedOperation<TeamId>.ReadVersion => Version;
}

/// <summary>The mark, by SQL, through the operation's own context: written without loading the root, so only the commit holds it.</summary>
[Port]
public interface IHeldMarks
{
    Task<Result<Unit>> WriteAsync(Guid mark, string tenant, CancellationToken ct);
}

[Adapter]
internal sealed class EfHeldMarks(HeldRootsDb db) : IHeldMarks
{
    public async Task<Result<Unit>> WriteAsync(Guid mark, string tenant, CancellationToken ct)
    {
        await db.Database.ExecuteSqlAsync($"insert into held_marks (id, tenant) values ({mark}, {tenant})", ct);
        return Unit.Value;
    }
}

internal sealed class HoldCatalogueHandler(IHeldMarks marks) : IOperationHandler<HoldCatalogue, Unit>
{
    public Task<Result<Unit>> HandleAsync(HoldCatalogue operation, OperationContext context, CancellationToken ct) =>
        marks.WriteAsync(operation.Mark, operation.Tenant, ct);
}

internal sealed class HoldCataloguePlatformHandler(IHeldMarks marks) : IOperationHandler<HoldCataloguePlatform, Unit>
{
    public Task<Result<Unit>> HandleAsync(HoldCataloguePlatform operation, OperationContext context, CancellationToken ct) =>
        marks.WriteAsync(operation.Mark, operation.Tenant, ct);
}

internal sealed class HoldCharterHandler(IHeldMarks marks) : IOperationHandler<HoldCharter, Unit>
{
    public Task<Result<Unit>> HandleAsync(HoldCharter operation, OperationContext context, CancellationToken ct) =>
        marks.WriteAsync(operation.Mark, operation.Tenant, ct);
}

internal sealed class HoldCharterPlatformHandler(IHeldMarks marks) : IOperationHandler<HoldCharterPlatform, Unit>
{
    public Task<Result<Unit>> HandleAsync(HoldCharterPlatform operation, OperationContext context, CancellationToken ct) =>
        marks.WriteAsync(operation.Mark, operation.Tenant, ct);
}
