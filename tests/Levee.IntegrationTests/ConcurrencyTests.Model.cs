using Levee.EntityFrameworkCore;
using Levee.Oxbow;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using Npgsql;
using Sample.Adapters;
using Sample.Contracts;

namespace Levee.IntegrationTests;

public sealed partial class ConcurrencyTests
{
    public static TheoryData<string, string> Unnamed() => new()
    {
        { nameof(EditPlain), "doesn't name the root it edits" },
        { nameof(EditEither), "names more than one root it edits" },
        { nameof(EditRack), "which keys Rack and Shelved in RestrictedDb" },
        { nameof(EditByName), "no aggregate root in RestrictedDb is keyed by one" },
        { nameof(EditPair), "Pair's key is composite (Left, Right)" },
    };

    [Theory]
    [MemberData(nameof(Unnamed))]
    public void A_versioned_operation_names_one_root_of_the_model(string operation, string refused)
    {
        using var db = operation == nameof(EditPair) ? (DbContext)Model<PairsDb>() : Model<RestrictedDb>();
        var type = typeof(ConcurrencyTests).Assembly.GetType($"Levee.IntegrationTests.{operation}")!;

        var (root, problem) = Levee.EntityFrameworkCore.VersionedRoots.Of(db, type);

        Assert.Null(root);
        Assert.Contains(refused, problem, StringComparison.Ordinal);
        Assert.Contains("Fix: ", problem, StringComparison.Ordinal);
    }

    [Fact]
    public void A_typed_id_names_the_one_root_it_keys()
    {
        using var db = Model<BinsDb>();

        var (root, problem) = Levee.EntityFrameworkCore.VersionedRoots.Of(db, typeof(EditBin));

        Assert.Null(problem);
        Assert.Equal(typeof(Bin), root!.ClrType);
    }

    [Fact]
    public async Task A_versioned_operation_whose_id_keys_more_than_one_root_is_refused_at_start()
    {
        using var host = Build<YardsDb>();

        var failure = await Record.ExceptionAsync(() => host.StartAsync(Ct));

        Assert.Contains("EditNote names the root it edits by a Guid, which keys Pallet and Yard in YardsDb", failure?.Message, StringComparison.Ordinal);
    }

    public static TheoryData<string, string?> Mappings() => new()
    {
        { nameof(OrdersDb), null },
        { nameof(OwnedOnTheRowDb), "Crate.Lid navigates to Lid, an owned type" },
        { nameof(TptOrdersDb), "aggregate root in an inheritance hierarchy" },
        { nameof(DerivedRootDb), "aggregate root in an inheritance hierarchy" },
        { nameof(SplitOrdersDb), "split across several" },
        { nameof(ChildTableDb), "Crate holds child rows (Slats), so a change to one is written as a write of Crate's row, but it has no column it may set to itself" },
        { nameof(RootReferenceDb), "Crate.Next navigates to Crate, another aggregate's root" },
        { nameof(OwnedTableDb), "Crate.Slats navigates to Slat, an owned type" },
        { nameof(OwnedSplitDb), "Crate.Lid navigates to Lid, an owned type" },
        { nameof(LinkedDb), "Crate.Tags links Crate to CrateTag many-to-many" },
        { nameof(CascadingDb), "by a key whose delete deletes Shelved" },
        { nameof(CascadingThroughDb), "by a key whose delete deletes Shelved" },
        { nameof(RestrictedDb), null },
    };

    [Theory]
    [MemberData(nameof(Mappings))]
    public void An_aggregate_is_mapped_in_the_shapes_its_version_covers(string context, string? refused)
    {
        using var db = context switch
        {
            nameof(OrdersDb) => (DbContext)Model<OrdersDb>(),
            nameof(OwnedOnTheRowDb) => Model<OwnedOnTheRowDb>(),
            nameof(TptOrdersDb) => Model<TptOrdersDb>(),
            nameof(DerivedRootDb) => Model<DerivedRootDb>(),
            nameof(SplitOrdersDb) => Model<SplitOrdersDb>(),
            nameof(ChildTableDb) => Model<ChildTableDb>(),
            nameof(RootReferenceDb) => Model<RootReferenceDb>(),
            nameof(OwnedTableDb) => Model<OwnedTableDb>(),
            nameof(OwnedSplitDb) => Model<OwnedSplitDb>(),
            nameof(CascadingDb) => Model<CascadingDb>(),
            nameof(CascadingThroughDb) => Model<CascadingThroughDb>(),
            nameof(RestrictedDb) => Model<RestrictedDb>(),
            _ => Model<LinkedDb>(),
        };

        var problem = Levee.EntityFrameworkCore.AggregateLanguage.Problem(db.Model);

        if (refused is null)
        {
            Assert.Null(problem);
        }
        else
        {
            Assert.Contains(refused, problem, StringComparison.Ordinal);
        }
    }

    /// <summary>A context's model alone, built without a database.</summary>
    private static TContext Model<TContext>()
        where TContext : DbContext =>
        (TContext)Activator.CreateInstance(typeof(TContext), new DbContextOptionsBuilder<TContext>().UseNpgsql("Host=unused").Options)!;

    [Fact]
    public void The_version_is_Postgres_s_own_and_no_migration_creates_it()
    {
        using var db = new SampleDbContext(new DbContextOptionsBuilder<SampleDbContext>().UseNpgsql("Host=unused").Options);

        var version = db.Model.FindEntityType(typeof(Sample.Domain.Note))!.FindProperty(nameof(Sample.Domain.Note.Version))!;

        Assert.Equal("xmin", version.GetColumnName());
        Assert.True(version.IsConcurrencyToken);
        Assert.DoesNotContain("xmin", db.Database.GenerateCreateScript(), StringComparison.Ordinal);
    }
}

/// <summary>An order split across a table per type: one version can't cover two rows.</summary>
internal sealed class TptOrdersDb(DbContextOptions<TptOrdersDb> options) : OrdersDb(options)
{
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        modelBuilder.Entity<Order2>().ToTable("orders2");
        modelBuilder.Entity<RushOrder>().ToTable("rush_orders");
    }
}

public sealed class RushOrder : Order2;

public class Order2 : IAggregateRoot
{
    public Guid Id { get; private set; }
}

internal sealed class DerivedRootDb(DbContextOptions<DerivedRootDb> options) : DbContext(options)
{
    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder) => configurationBuilder.AddLeveeConventions();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Plain>();
        modelBuilder.Entity<RootOfPlain>();
    }
}

public class Plain
{
    public Guid Id { get; private set; }
}

/// <summary>Only the derived type is a root, its base a plain entity sharing its table.</summary>
public sealed class RootOfPlain : Plain, IAggregateRoot;

/// <summary>An order whose tenant lives in a table of its own: an edit there is no write of the order's row.</summary>
internal sealed class SplitOrdersDb(DbContextOptions<SplitOrdersDb> options) : OrdersDb(options)
{
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        modelBuilder.Entity<Order>().SplitToTable("order_tenants", t => t.Property(o => o.Tenant));
    }
}

/// <summary>A crate's parts owned on its own row, in a JSON column and on its table: entities still, with keys of their own.</summary>
internal sealed class OwnedOnTheRowDb(DbContextOptions<OwnedOnTheRowDb> options) : DbContext(options)
{
    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder) => configurationBuilder.AddLeveeConventions();

    protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.Entity<Crate>(e =>
    {
        e.OwnsMany(c => c.Slats, s => s.ToJson());
        e.OwnsOne(c => c.Lid);
        e.Ignore(c => c.Next);
        e.Ignore(c => c.Tags);
    });
}

/// <summary>A crate's slats, each an entity on a table of its own.</summary>
internal sealed class ChildTableDb(DbContextOptions<ChildTableDb> options) : DbContext(options)
{
    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder) => configurationBuilder.AddLeveeConventions();

    protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.Entity<Crate>(e =>
    {
        e.HasMany(c => c.Slats).WithOne();
        e.Ignore(c => c.Lid);
        e.Ignore(c => c.Next);
        e.Ignore(c => c.Tags);
    });
}

/// <summary>A crate that navigates to another aggregate's root.</summary>
internal sealed class RootReferenceDb(DbContextOptions<RootReferenceDb> options) : DbContext(options)
{
    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder) => configurationBuilder.AddLeveeConventions();

    protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.Entity<Crate>(e =>
    {
        e.HasOne(c => c.Next).WithMany();
        e.Ignore(c => c.Slats);
        e.Ignore(c => c.Lid);
        e.Ignore(c => c.Tags);
    });
}

/// <summary>A crate's slats owned, but on a table of their own (EF's default for OwnsMany).</summary>
internal sealed class OwnedTableDb(DbContextOptions<OwnedTableDb> options) : DbContext(options)
{
    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder) => configurationBuilder.AddLeveeConventions();

    protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.Entity<Crate>(e =>
    {
        e.OwnsMany(c => c.Slats);
        e.Ignore(c => c.Lid);
        e.Ignore(c => c.Next);
        e.Ignore(c => c.Tags);
    });
}

/// <summary>A crate's lid on its row, but one of its properties split onto a table of its own.</summary>
internal sealed class OwnedSplitDb(DbContextOptions<OwnedSplitDb> options) : DbContext(options)
{
    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder) => configurationBuilder.AddLeveeConventions();

    protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.Entity<Crate>(e =>
    {
        e.OwnsOne(c => c.Lid, l => l.SplitToTable("lid_colors", t => t.Property(x => x.Color)));
        e.Ignore(c => c.Slats);
        e.Ignore(c => c.Next);
        e.Ignore(c => c.Tags);
    });
}

/// <summary>A crate that refers to the shelf it's on by its id, with EF's default for a required key: deleting the shelf deletes it.</summary>
internal class CascadingDb : DbContext
{
    public CascadingDb(DbContextOptions<CascadingDb> options)
        : base(options)
    {
    }

    protected CascadingDb(DbContextOptions options)
        : base(options)
    {
    }

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder) => configurationBuilder.AddLeveeConventions();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Rack>();
        modelBuilder.Entity<Shelved>().HasOne<Rack>().WithMany().HasForeignKey(c => c.Rack);
    }
}

/// <summary>A crate on a bay that isn't an aggregate, with EF's default for a required key: deleting the bay deletes it.</summary>
internal sealed class CascadingThroughDb(DbContextOptions<CascadingThroughDb> options) : DbContext(options)
{
    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder) => configurationBuilder.AddLeveeConventions();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Bay>();
        modelBuilder.Entity<Shelved>().HasOne<Bay>().WithMany().HasForeignKey(c => c.Rack);
    }
}

public sealed class Bay
{
    public Guid Id { get; private set; }
}

/// <summary>The same reference, restricted: a shelf with crates on it isn't deleted.</summary>
internal sealed class RestrictedDb(DbContextOptions<RestrictedDb> options) : CascadingDb(options)
{
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        modelBuilder.Entity<Shelved>().HasOne<Rack>().WithMany().HasForeignKey(c => c.Rack).OnDelete(DeleteBehavior.Restrict);
    }
}

public sealed class Rack : IAggregateRoot
{
    public Guid Id { get; private set; }
}

public sealed class Shelved : IAggregateRoot
{
    public Guid Id { get; private set; }

    public Guid Rack { get; private set; }
}

/// <summary>A crate linked to tags many-to-many: the link is a row of a join table.</summary>
internal sealed class LinkedDb(DbContextOptions<LinkedDb> options) : DbContext(options)
{
    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder) => configurationBuilder.AddLeveeConventions();

    protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.Entity<Crate>(e =>
    {
        e.HasMany(c => c.Tags).WithMany();
        e.Ignore(c => c.Slats);
        e.Ignore(c => c.Lid);
        e.Ignore(c => c.Next);
    });
}

public sealed class Crate : IAggregateRoot
{
    public Guid Id { get; private set; }

    public List<Slat> Slats { get; private set; } = [];

    public Lid? Lid { get; private set; }

    public Crate? Next { get; private set; }

    public List<CrateTag> Tags { get; private set; } = [];
}

public sealed class Slat
{
    public Guid Id { get; private set; }
}

public sealed class Lid
{
    public string Color { get; private set; } = "";

    public string Finish { get; private set; } = "";
}

public sealed class CrateTag
{
    public Guid Id { get; private set; }
}

// Not operations: what start would find of each, checked against a model alone.
public sealed record EditPlain(uint Version) : IVersionedOperation
{
    uint IVersionedOperation.ExpectedVersion => Version;
}

public sealed record EditEither(Guid Id, string Name, uint Version) : IVersionedOperation<Guid>, IVersionedOperation<string>
{
    uint IVersionedOperation.ExpectedVersion => Version;

    Guid IVersionedOperation<Guid>.RootId => Id;

    string IVersionedOperation<string>.RootId => Name;
}

public sealed record EditRack(Guid Id, uint Version) : IVersionedOperation<Guid>
{
    uint IVersionedOperation.ExpectedVersion => Version;

    Guid IVersionedOperation<Guid>.RootId => Id;
}

public sealed record EditByName(string Name, uint Version) : IVersionedOperation<string>
{
    uint IVersionedOperation.ExpectedVersion => Version;

    string IVersionedOperation<string>.RootId => Name;
}

public sealed record EditPair(Guid Left, uint Version) : IVersionedOperation<Guid>
{
    uint IVersionedOperation.ExpectedVersion => Version;

    Guid IVersionedOperation<Guid>.RootId => Left;
}

public sealed record EditBin(BinId Bin, uint Version) : IVersionedOperation<BinId>
{
    uint IVersionedOperation.ExpectedVersion => Version;

    BinId IVersionedOperation<BinId>.RootId => Bin;
}

/// <summary>A root keyed by two ids together.</summary>
internal sealed class PairsDb(DbContextOptions<PairsDb> options) : DbContext(options)
{
    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder) => configurationBuilder.AddLeveeConventions();

    protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.Entity<Pair>().HasKey(p => new { p.Left, p.Right });
}

public sealed class Pair : IAggregateRoot
{
    public Guid Left { get; private set; }

    public Guid Right { get; private set; }
}

public readonly record struct BinId(Guid Value);

public readonly record struct TrayId(Guid Value);

/// <summary>Two roots keyed by Guids, each through a typed id of its own.</summary>
internal sealed class BinsDb(DbContextOptions<BinsDb> options) : DbContext(options)
{
    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder) => configurationBuilder.AddLeveeConventions();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Bin>(e =>
        {
            e.ToTable("bins");
            e.Property(b => b.Id).HasColumnName("id").HasConversion(id => id.Value, value => new BinId(value));
        });
        modelBuilder.Entity<Tray>(e =>
        {
            e.ToTable("trays");
            e.Property(t => t.Id).HasColumnName("id").HasConversion(id => id.Value, value => new TrayId(value));
        });
    }
}

public sealed class Bin : IAggregateRoot
{
    public BinId Id { get; private set; }
}

public sealed class Tray : IAggregateRoot
{
    public TrayId Id { get; private set; }
}
