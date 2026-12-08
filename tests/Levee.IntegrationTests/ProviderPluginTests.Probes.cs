using Levee.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Pgvector;

namespace Levee.IntegrationTests;

/// <summary>A passage and its embedding: a column only a provider plugin (pgvector's) maps.</summary>
public sealed class Passage : IAggregateRoot
{
    private Passage(Guid id, string tenant, string text, Vector embedding)
    {
        Id = id;
        Tenant = tenant;
        Text = text;
        Embedding = embedding;
    }

    public Guid Id { get; private set; }

    public string Tenant { get; private set; }

    public string Text { get; private set; }

    public Vector Embedding { get; private set; }

    public static Passage Write(Guid id, string tenant, string text, float[] embedding) => new(id, tenant, text, new Vector(embedding));
}

internal sealed class PassagesDb(DbContextOptions<PassagesDb> options) : DbContext(options)
{
    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder) => configurationBuilder.AddLeveeConventions();

    protected override void OnModelCreating(ModelBuilder modelBuilder) => Passages.Map(modelBuilder);
}

/// <summary>The same model with no design-time factory beside it: <c>HoldAggregates</c> has only a bare provider to build it with.</summary>
internal sealed class UnfactoredPassagesDb(DbContextOptions<UnfactoredPassagesDb> options) : DbContext(options)
{
    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder) => configurationBuilder.AddLeveeConventions();

    protected override void OnModelCreating(ModelBuilder modelBuilder) => Passages.Map(modelBuilder);
}

/// <summary>The same model with two design-time factories beside it, so which configures it is unknown.</summary>
internal sealed class TwiceFactoredPassagesDb(DbContextOptions<TwiceFactoredPassagesDb> options) : DbContext(options)
{
    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder) => configurationBuilder.AddLeveeConventions();

    protected override void OnModelCreating(ModelBuilder modelBuilder) => Passages.Map(modelBuilder);
}

internal sealed class DesignTimeTwiceFactoredPassagesDb : IDesignTimeDbContextFactory<TwiceFactoredPassagesDb>
{
    public TwiceFactoredPassagesDb CreateDbContext(string[] args) => new(new DbContextOptionsBuilder<TwiceFactoredPassagesDb>().UseNpgsql("Host=localhost", o => o.UseVector()).Options);
}

internal sealed class OtherDesignTimeTwiceFactoredPassagesDb : IDesignTimeDbContextFactory<TwiceFactoredPassagesDb>
{
    public TwiceFactoredPassagesDb CreateDbContext(string[] args) => new(new DbContextOptionsBuilder<TwiceFactoredPassagesDb>().UseNpgsql("Host=localhost").Options);
}

/// <summary>A context whose derived context's factory is no factory of its own: built on the bare provider.</summary>
internal class CataloguesDb : DbContext
{
    public CataloguesDb(DbContextOptions<CataloguesDb> options)
        : base(options)
    {
    }

    protected CataloguesDb(DbContextOptions options)
        : base(options)
    {
    }

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder) => configurationBuilder.AddLeveeConventions();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.AddLeveeAudit();
        modelBuilder.Entity<HeldCatalogue>(e =>
        {
            e.ToTable("held_catalogues");
            e.Property(c => c.Id).HasColumnName("id");
            e.Property(c => c.Name).HasColumnName("name");
        });
    }
}

internal sealed class CataloguedPassagesDb(DbContextOptions<CataloguedPassagesDb> options) : CataloguesDb(options)
{
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        Passages.Map(modelBuilder);
    }
}

internal sealed class DesignTimeCataloguedPassagesDb : IDesignTimeDbContextFactory<CataloguedPassagesDb>
{
    public CataloguedPassagesDb CreateDbContext(string[] args) => new(new DbContextOptionsBuilder<CataloguedPassagesDb>().UseNpgsql("Host=localhost", o => o.UseVector()).Options);
}

/// <summary>A model invalid in itself (a root with no key), with no factory: what EF refuses is the model's own.</summary>
internal sealed class KeylessDb(DbContextOptions<KeylessDb> options) : DbContext(options)
{
    protected override void OnModelCreating(ModelBuilder modelBuilder) =>
        modelBuilder.Entity<Keyless>(e => e.ToTable("keyless").Property(k => k.Name).HasColumnName("name"));
}

public sealed class Keyless
{
    public string Name { get; private set; } = "";
}

/// <summary>A context its options alone can't make: only its factory knows what else it takes.</summary>
internal sealed class ClockedPassagesDb(DbContextOptions<ClockedPassagesDb> options, TimeProvider clock) : DbContext(options)
{
    public TimeProvider Clock { get; } = clock;

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder) => configurationBuilder.AddLeveeConventions();

    protected override void OnModelCreating(ModelBuilder modelBuilder) => Passages.Map(modelBuilder);
}

internal sealed class DesignTimeClockedPassagesDb : IDesignTimeDbContextFactory<ClockedPassagesDb>
{
    public ClockedPassagesDb CreateDbContext(string[] args) =>
        new(new DbContextOptionsBuilder<ClockedPassagesDb>().UseNpgsql("Host=localhost", o => o.UseVector()).Options, TimeProvider.System);
}

internal static class Passages
{
    public static void Map(ModelBuilder modelBuilder)
    {
        modelBuilder.AddLeveeAudit();
        modelBuilder.HasPostgresExtension("vector");
        modelBuilder.Entity<Passage>(e =>
        {
            e.ToTable("passages");
            e.HasKey(p => p.Id);
            e.Property(p => p.Id).HasColumnName("id").ValueGeneratedNever();
            e.Property(p => p.Tenant).HasColumnName("tenant");
            e.Property(p => p.Text).HasColumnName("text");
            e.Property(p => p.Embedding).HasColumnName("embedding").HasColumnType("vector(3)");
        });
    }
}

/// <summary>dotnet ef's, as the docs write it, with the plugin the app's AddDbContext configures.</summary>
internal sealed class DesignTimePassagesDb : IDesignTimeDbContextFactory<PassagesDb>
{
    public PassagesDb CreateDbContext(string[] args) => new(new DbContextOptionsBuilder<PassagesDb>().UseNpgsql("Host=localhost", o => o.UseVector()).Options);
}

[Operation("probe.passage_keep", "member", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record KeepPassage(Guid Id, string Tenant, string Text, float[] Embedding) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

/// <summary>The passages, as the handler reaches them: an interface, so no second context joins every other test's host.</summary>
internal interface IPassages
{
    void Add(Passage passage);
}

internal sealed class EfPassages(PassagesDb db) : IPassages
{
    public void Add(Passage passage) => db.Add(passage);
}

internal sealed class KeepPassageHandler(IPassages passages) : IOperationHandler<KeepPassage, Unit>
{
    public Task<Result<Unit>> HandleAsync(KeepPassage operation, OperationContext context, CancellationToken ct)
    {
        passages.Add(Passage.Write(operation.Id, operation.Tenant, operation.Text, operation.Embedding));
        return Task.FromResult<Result<Unit>>(Unit.Value);
    }
}
