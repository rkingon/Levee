using Levee.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;

namespace Levee.IntegrationTests;

/// <summary>The one shape a child row is mapped in, and each shape that broke a general design, refused at start with its fix.</summary>
public sealed class ChildRowShapeTests
{
    public static TheoryData<string, string?> Shapes() => new()
    {
        { nameof(InvoicesDb), null },
        { nameof(BackNavigationDb), null },
        { nameof(GrandchildDb), "Line.Notes navigates from Line, a child row of Invoice.Lines, to LineNote" },
        { nameof(GrandchildByKeyDb), "LineNote holds a key to Line, a child row of Invoice.Lines" },
        { nameof(KeyedFromAnotherRootDb), "Shipment holds a key to Line, a child row of Invoice.Lines" },
        { nameof(ManyToManyDb), "Invoice.Tags links Invoice to Tag many-to-many" },
        { nameof(ChildManyToManyDb), "Line.Tags links Line, a child row of Invoice.Lines, to Tag many-to-many" },
        { nameof(SplitChildDb), "Line, a child row of Invoice.Lines, is mapped to no table, split across several" },
        { nameof(ViewChildDb), "Line, a child row of Invoice.Lines, is mapped to no table, split across several" },
        { nameof(InheritedChildDb), "Line, a child row of Invoice.Lines, is in an inheritance hierarchy" },
        { nameof(OwnedChildrenDb), "Invoice.Lines navigates to Line, an owned type" },
        { nameof(OwnedOnChildDb), "Line.Note navigates to LineNote, an owned type" },
        { nameof(TwoCollectionsDb), "Invoice holds Line rows in two collections, Credits and Lines" },
        { nameof(TwoRootsDb), "Line is held by both Invoice.Lines and Quote.Lines" },
        { nameof(ChildCascadeDb), "Line refers to Product by a key whose delete deletes Line" },
        { nameof(ChildSetNullDb), "Line refers to Product by a key whose delete changes Line" },
        { nameof(ChildNavigatesToRootDb), "Line.Product navigates from Line, a child row of Invoice.Lines, to Product" },
        { nameof(OptionalParentDb), "is held by a key to Invoice that's optional" },
        { nameof(RestrictedParentDb), "is held by a key to Invoice that's optional, isn't deleted with it" },
        { nameof(CompositeChildKeyDb), "Line, a child row of Invoice.Lines, is keyed by more than one column" },
        { nameof(NotIncludedDb), "Invoice.Lines isn't loaded with Invoice" },
        { nameof(UnversionedChildDb), "Line, a child row of Invoice.Lines, has no version, Postgres's xmin" },
        { nameof(SingleChildDb), "Invoice.Summary navigates to one LineNote, an entity, from an aggregate root" },
        { nameof(StrayChildDb), "Line is deleted with Invoice (a cascade key) but isn't one of its child rows" },
        { nameof(TableAndViewChildDb), "Line, a child row of Invoice.Lines, is mapped to no table, split across several, read from somewhere else" },
        { nameof(ViewedRootDb), "Invoice is an aggregate root mapped to no table, split across several, or read from somewhere else than its table" },
        { nameof(OwnedStrayDb), "StickerNote is deleted with Invoice (a cascade key) but isn't one of its child rows" },
        { nameof(ColumnsItemsDb), null },
        { nameof(JsonItemsDb), "Item.Size, on Item, a child row of Basket.Items, is a complex type kept in JSON or one that may be absent" },
        { nameof(OptionalItemsDb), "Item.Extra, on Item, a child row of Basket.Items, is a complex type kept in JSON or one that may be absent" },
        { nameof(CompositeRootDb), "Basket holds child rows (Items) but is keyed by more than one column" },
        { nameof(TextRootDb), "Album holds child rows (Tracks) but is keyed by a text column, where the audit names a root holding children by a uuid or integer key" },
        { nameof(GuidAsTextRootDb), "Invoice holds child rows (Lines) but is keyed by a text column, where the audit names a root holding children by a uuid or integer key" },
        { nameof(NestedOptionalItemsDb), "Box.Inner, on Item, a child row of Basket.Items, is a complex type kept in JSON or one that may be absent" },
        { nameof(ComplexOnlyRootDb), null },
        { nameof(TimedPagesDb), "Page`1, a child row of Book`1.Pages, is keyed by DateTimeOffset" },
        { nameof(ArrayRootDb), null },
        { nameof(MarkedChildKeyDb), "WardBadge's key Id is marked secret or personal" },
        { nameof(MarkedRootKeyDb), "Patient's key Id is marked secret or personal" },
        { nameof(IdentityOnlyRootDb), "Scorecard holds child rows (Marks), so a change to one is written as a write of Scorecard's row, but it has no column it may set to itself" },
    };

    public static TheoryData<Type, ValueGenerated> Keys() => new()
    {
        { typeof(IntPagesDb), ValueGenerated.OnAdd },
        { typeof(LongPagesDb), ValueGenerated.OnAdd },
        { typeof(TextPagesDb), ValueGenerated.Never },
        { typeof(TypedPagesDb), ValueGenerated.Never },
    };

    /// <summary>A child keyed by any one column the model can build: the convention leaves the app's Guid id alone, and an identity the store's.</summary>
    [Theory]
    [MemberData(nameof(Keys))]
    public void A_child_is_keyed_by_one_column_of_any_type(Type context, ValueGenerated generated)
    {
        using var db = (DbContext)Activator.CreateInstance(context, new DbContextOptionsBuilder().UseNpgsql("Host=unused").Options)!;

        Assert.Null(AggregateLanguage.Problem(db.Model));
        Assert.Equal(generated, db.Model.GetEntityTypes().Single(e => e.ClrType.Name.StartsWith("Page", StringComparison.Ordinal)).FindPrimaryKey()!.Properties[0].ValueGenerated);
    }

    [Theory]
    [MemberData(nameof(Shapes))]
    public void A_child_row_is_mapped_in_one_shape(string context, string? refused)
    {
        using var db = (DbContext)Activator.CreateInstance(typeof(ChildRowShapeTests).Assembly.GetType($"Levee.IntegrationTests.{context}")
            ?? typeof(ChildRowShapeTests).Assembly.GetTypes().Single(t => t.Name == context),
            new DbContextOptionsBuilder().UseNpgsql("Host=unused").Options)!;

        var problem = AggregateLanguage.Problem(db.Model);

        if (refused is null)
        {
            Assert.Null(problem);
        }
        else
        {
            Assert.Contains(refused, problem, StringComparison.Ordinal);
            Assert.Contains("Fix: ", problem, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void A_roots_children_load_with_it()
    {
        using var db = new InvoicesDb(new DbContextOptionsBuilder().UseNpgsql("Host=unused").Options);

        Assert.True(db.Model.FindEntityType(typeof(Invoice))!.FindNavigation(nameof(Invoice.Lines))!.IsEagerLoaded);
    }
}

public sealed class Invoice : IAggregateRoot
{
    public Guid Id { get; private set; }

    public string Tenant { get; private set; } = "";

    public List<Line> Lines { get; private set; } = [];

    public List<Line> Credits { get; private set; } = [];

    public List<Tag> Tags { get; private set; } = [];

    public LineNote? Summary { get; private set; }
}

public sealed class Quote : IAggregateRoot
{
    public Guid Id { get; private set; }

    public List<Line> Lines { get; private set; } = [];
}

public sealed class Product : IAggregateRoot
{
    public Guid Id { get; private set; }
}

public sealed class Shipment : IAggregateRoot
{
    public Guid Id { get; private set; }

    public Guid LineId { get; private set; }
}

public class Line
{
    public Guid Id { get; private set; }

    public Guid InvoiceId { get; private set; }

    public Guid? QuoteId { get; private set; }

    public Guid? ProductId { get; private set; }

    public string Sku { get; private set; } = "";

    public Invoice? Invoice { get; private set; }

    public Product? Product { get; private set; }

    public List<LineNote> Notes { get; private set; } = [];

    public List<Tag> Tags { get; private set; } = [];

    public LineNote? Note { get; private set; }
}

public sealed class DiscountLine : Line;

public sealed class LineNote
{
    public Guid Id { get; private set; }

    public Guid LineId { get; private set; }

    public string Text { get; private set; } = "";
}

public sealed class Tag
{
    public Guid Id { get; private set; }
}

/// <summary>The conventional shape: an invoice's lines on a table of their own, unique by SKU within an invoice, one referring to a product by its id.</summary>
public class InvoicesDb(DbContextOptions options) : DbContext(options)
{
    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder) => configurationBuilder.AddLeveeConventions();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Product>();
        modelBuilder.Entity<Invoice>(e =>
        {
            e.Ignore(i => i.Credits);
            e.Ignore(i => i.Tags);
            e.Ignore(i => i.Summary);
            e.HasMany(i => i.Lines).WithOne().HasForeignKey(l => l.InvoiceId).IsRequired();
        });
        modelBuilder.Entity<Line>(e =>
        {
            e.ToTable("lines");
            e.Ignore(l => l.Invoice);
            e.Ignore(l => l.Product);
            e.Ignore(l => l.Notes);
            e.Ignore(l => l.Tags);
            e.Ignore(l => l.Note);
            e.Ignore(l => l.QuoteId);
            e.HasIndex(l => new { l.InvoiceId, l.Sku }).IsUnique();
            e.HasOne<Product>().WithMany().HasForeignKey(l => l.ProductId).OnDelete(DeleteBehavior.Restrict);
        });
        Shape(modelBuilder);
    }

    protected virtual void Shape(ModelBuilder modelBuilder)
    {
    }
}

/// <summary>A line that navigates up to its invoice: the one navigation a child has.</summary>
public sealed class BackNavigationDb(DbContextOptions options) : InvoicesDb(options)
{
    protected override void Shape(ModelBuilder modelBuilder) =>
        modelBuilder.Entity<Invoice>().HasMany(i => i.Lines).WithOne(l => l.Invoice).HasForeignKey(l => l.InvoiceId).IsRequired();
}

public sealed class GrandchildDb(DbContextOptions options) : InvoicesDb(options)
{
    protected override void Shape(ModelBuilder modelBuilder) => modelBuilder.Entity<Line>().HasMany(l => l.Notes).WithOne().HasForeignKey(n => n.LineId);
}

public sealed class GrandchildByKeyDb(DbContextOptions options) : InvoicesDb(options)
{
    protected override void Shape(ModelBuilder modelBuilder) =>
        modelBuilder.Entity<LineNote>().HasOne<Line>().WithMany().HasForeignKey(n => n.LineId).OnDelete(DeleteBehavior.Restrict);
}

public sealed class KeyedFromAnotherRootDb(DbContextOptions options) : InvoicesDb(options)
{
    protected override void Shape(ModelBuilder modelBuilder) =>
        modelBuilder.Entity<Shipment>().HasOne<Line>().WithMany().HasForeignKey(s => s.LineId).OnDelete(DeleteBehavior.Restrict);
}

public sealed class ManyToManyDb(DbContextOptions options) : InvoicesDb(options)
{
    protected override void Shape(ModelBuilder modelBuilder) => modelBuilder.Entity<Invoice>().HasMany(i => i.Tags).WithMany();
}

public sealed class ChildManyToManyDb(DbContextOptions options) : InvoicesDb(options)
{
    protected override void Shape(ModelBuilder modelBuilder) => modelBuilder.Entity<Line>().HasMany(l => l.Tags).WithMany();
}

public sealed class SplitChildDb(DbContextOptions options) : InvoicesDb(options)
{
    protected override void Shape(ModelBuilder modelBuilder)
    {
        var line = modelBuilder.Entity<Line>();
        line.Metadata.RemoveIndex(line.Metadata.GetIndexes().Single(i => i.IsUnique));
        line.SplitToTable("line_skus", t => t.Property(l => l.Sku));
    }
}

public sealed class ViewChildDb(DbContextOptions options) : InvoicesDb(options)
{
    protected override void Shape(ModelBuilder modelBuilder) => modelBuilder.Entity<Line>().ToTable((string?)null).ToView("lines_view");
}

public sealed class InheritedChildDb(DbContextOptions options) : InvoicesDb(options)
{
    protected override void Shape(ModelBuilder modelBuilder) => modelBuilder.Entity<DiscountLine>();
}

public sealed class OwnedChildrenDb(DbContextOptions options) : DbContext(options)
{
    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder) => configurationBuilder.AddLeveeConventions();

    protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.Entity<Invoice>(e =>
    {
        e.Ignore(i => i.Credits);
        e.Ignore(i => i.Tags);
        e.Ignore(i => i.Summary);
        e.OwnsMany(i => i.Lines, l =>
        {
            l.Ignore(x => x.Invoice);
            l.Ignore(x => x.Product);
            l.Ignore(x => x.Notes);
            l.Ignore(x => x.Tags);
            l.Ignore(x => x.Note);
        });
    });
}

public sealed class OwnedOnChildDb(DbContextOptions options) : InvoicesDb(options)
{
    protected override void Shape(ModelBuilder modelBuilder) => modelBuilder.Entity<Line>().OwnsOne(l => l.Note);
}

public sealed class TwoCollectionsDb(DbContextOptions options) : InvoicesDb(options)
{
    protected override void Shape(ModelBuilder modelBuilder) => modelBuilder.Entity<Invoice>().HasMany(i => i.Credits).WithOne().HasForeignKey(l => l.QuoteId);
}

public sealed class TwoRootsDb(DbContextOptions options) : InvoicesDb(options)
{
    protected override void Shape(ModelBuilder modelBuilder) =>
        modelBuilder.Entity<Quote>().HasMany(q => q.Lines).WithOne().HasForeignKey(l => l.QuoteId).IsRequired();
}

public sealed class ChildCascadeDb(DbContextOptions options) : InvoicesDb(options)
{
    protected override void Shape(ModelBuilder modelBuilder) =>
        modelBuilder.Entity<Line>().HasOne<Product>().WithMany().HasForeignKey(l => l.ProductId).OnDelete(DeleteBehavior.Cascade);
}

public sealed class ChildSetNullDb(DbContextOptions options) : InvoicesDb(options)
{
    protected override void Shape(ModelBuilder modelBuilder) =>
        modelBuilder.Entity<Line>().HasOne<Product>().WithMany().HasForeignKey(l => l.ProductId).OnDelete(DeleteBehavior.SetNull);
}

public sealed class ChildNavigatesToRootDb(DbContextOptions options) : InvoicesDb(options)
{
    protected override void Shape(ModelBuilder modelBuilder) =>
        modelBuilder.Entity<Line>().HasOne(l => l.Product).WithMany().HasForeignKey(l => l.ProductId).OnDelete(DeleteBehavior.Restrict);
}

public sealed class OptionalParentDb(DbContextOptions options) : InvoicesDb(options)
{
    protected override void Shape(ModelBuilder modelBuilder) => modelBuilder.Entity<Invoice>().HasMany(i => i.Lines).WithOne().HasForeignKey(l => l.InvoiceId).IsRequired(false);
}

public sealed class RestrictedParentDb(DbContextOptions options) : InvoicesDb(options)
{
    protected override void Shape(ModelBuilder modelBuilder) =>
        modelBuilder.Entity<Invoice>().HasMany(i => i.Lines).WithOne().HasForeignKey(l => l.InvoiceId).OnDelete(DeleteBehavior.Restrict);
}

public sealed class CompositeChildKeyDb(DbContextOptions options) : InvoicesDb(options)
{
    protected override void Shape(ModelBuilder modelBuilder) => modelBuilder.Entity<Line>().HasKey(l => new { l.InvoiceId, l.Sku });
}

public sealed class NotIncludedDb(DbContextOptions options) : InvoicesDb(options)
{
    protected override void Shape(ModelBuilder modelBuilder) => modelBuilder.Entity<Invoice>().Navigation(i => i.Lines).AutoInclude(false);
}

/// <summary>A line whose version the app mapped to a column of its own: no write moves it.</summary>
public sealed class UnversionedChildDb(DbContextOptions options) : InvoicesDb(options)
{
    protected override void Shape(ModelBuilder modelBuilder) => modelBuilder.Entity<Line>().Property<uint>("xmin").HasColumnName("version");
}

public sealed class SingleChildDb(DbContextOptions options) : InvoicesDb(options)
{
    protected override void Shape(ModelBuilder modelBuilder) => modelBuilder.Entity<Invoice>().HasOne(i => i.Summary).WithOne().HasForeignKey<LineNote>(n => n.LineId);
}

/// <summary>A line deleted with its invoice that the invoice doesn't hold: a child written apart from the root's collection.</summary>
public sealed class StrayChildDb(DbContextOptions options) : DbContext(options)
{
    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder) => configurationBuilder.AddLeveeConventions();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Invoice>(e =>
        {
            e.Ignore(i => i.Lines);
            e.Ignore(i => i.Credits);
            e.Ignore(i => i.Tags);
            e.Ignore(i => i.Summary);
        });
        modelBuilder.Entity<Line>(e =>
        {
            e.Ignore(l => l.Invoice);
            e.Ignore(l => l.Product);
            e.Ignore(l => l.Notes);
            e.Ignore(l => l.Tags);
            e.Ignore(l => l.Note);
            e.Ignore(l => l.QuoteId);
            e.Ignore(l => l.ProductId);
            e.HasOne<Invoice>().WithMany().HasForeignKey(l => l.InvoiceId);
        });
    }
}

public sealed class TableAndViewChildDb(DbContextOptions options) : InvoicesDb(options)
{
    protected override void Shape(ModelBuilder modelBuilder) => modelBuilder.Entity<Line>().ToView("lines_read");
}

public sealed class ViewedRootDb(DbContextOptions options) : InvoicesDb(options)
{
    protected override void Shape(ModelBuilder modelBuilder) => modelBuilder.Entity<Invoice>().ToTable("invoices").ToView("invoices_read");
}

/// <summary>A label of no aggregate, owning a note deleted with an invoice: an owned dependent the invoice doesn't hold.</summary>
public sealed class Sticker
{
    public Guid Id { get; private set; }

    public StickerNote Note { get; private set; } = new();
}

public sealed class StickerNote
{
    public Guid InvoiceId { get; private set; }

    public string Text { get; private set; } = "";
}

public sealed class OwnedStrayDb(DbContextOptions options) : InvoicesDb(options)
{
    protected override void Shape(ModelBuilder modelBuilder) =>
        modelBuilder.Entity<Sticker>().OwnsOne(l => l.Note, n => n.HasOne<Invoice>().WithMany().HasForeignKey(x => x.InvoiceId).OnDelete(DeleteBehavior.Cascade));
}

public sealed class Basket : IAggregateRoot
{
    public Guid Id { get; private set; }

    public string Tenant { get; private set; } = "";

    public List<Item> Items { get; private set; } = [];
}

public sealed class Item
{
    public Guid Id { get; private set; }

    public Guid BasketId { get; private set; }

    public string BasketTenant { get; private set; } = "";

    public Size Size { get; private set; } = new(1, 1);

    public Size? Extra { get; private set; }

    public Box Box { get; private set; } = new();
}

public sealed class Box
{
    public Size Outer { get; private set; } = new(1, 1);

    public Size? Inner { get; private set; }
}

public sealed record Size(int Width, int Height);

public class ColumnsItemsDb(DbContextOptions options) : DbContext(options)
{
    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder) => configurationBuilder.AddLeveeConventions();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Basket>().HasMany(b => b.Items).WithOne().HasForeignKey(i => i.BasketId).IsRequired();
        modelBuilder.Entity<Item>(e =>
        {
            e.Ignore(i => i.BasketTenant);
            e.Ignore(i => i.Extra);
            Sized(e);
            Boxed(e);
        });
    }

    protected virtual void Boxed(Microsoft.EntityFrameworkCore.Metadata.Builders.EntityTypeBuilder<Item> item) => item.Ignore(i => i.Box);

    protected virtual void Sized(Microsoft.EntityFrameworkCore.Metadata.Builders.EntityTypeBuilder<Item> item) => item.ComplexProperty(i => i.Size);
}

public sealed class JsonItemsDb(DbContextOptions options) : ColumnsItemsDb(options)
{
    protected override void Sized(Microsoft.EntityFrameworkCore.Metadata.Builders.EntityTypeBuilder<Item> item) => item.ComplexProperty(i => i.Size, s => s.ToJson());
}

public sealed class OptionalItemsDb(DbContextOptions options) : ColumnsItemsDb(options)
{
    protected override void Sized(Microsoft.EntityFrameworkCore.Metadata.Builders.EntityTypeBuilder<Item> item)
    {
        item.ComplexProperty(i => i.Size);
        item.ComplexProperty(i => i.Extra);
    }
}

public sealed class CompositeRootDb(DbContextOptions options) : DbContext(options)
{
    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder) => configurationBuilder.AddLeveeConventions();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Basket>().HasKey(b => new { b.Id, b.Tenant });
        modelBuilder.Entity<Basket>().HasMany(b => b.Items).WithOne().HasForeignKey(i => new { i.BasketId, i.BasketTenant }).IsRequired();
        modelBuilder.Entity<Item>(e =>
        {
            e.Ignore(i => i.Extra);
            e.Ignore(i => i.Box);
            e.ComplexProperty(i => i.Size);
        });
    }
}

/// <summary>A required box whose inner size may be absent: optional, one level down.</summary>
public sealed class NestedOptionalItemsDb(DbContextOptions options) : ColumnsItemsDb(options)
{
    protected override void Boxed(Microsoft.EntityFrameworkCore.Metadata.Builders.EntityTypeBuilder<Item> item) =>
        item.ComplexProperty(i => i.Box, b =>
        {
            b.ComplexProperty(x => x.Outer);
            b.ComplexProperty(x => x.Inner);
        });
}

public sealed class Plot : IAggregateRoot
{
    public Guid Id { get; private set; }

    public Size Spec { get; private set; } = new(1, 1);

    public List<Plant> Plants { get; private set; } = [];
}

public sealed class Plant
{
    public Guid Id { get; private set; }

    public Guid PlotId { get; private set; }
}

/// <summary>A root whose key is the store's and whose one value of its own is a complex value's column: the column it's written by.</summary>
public sealed class ComplexOnlyRootDb(DbContextOptions options) : DbContext(options)
{
    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder) => configurationBuilder.AddLeveeConventions();

    protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.Entity<Plot>(e =>
    {
        e.Property(p => p.Id).ValueGeneratedOnAdd();
        e.ComplexProperty(p => p.Spec);
        e.HasMany(p => p.Plants).WithOne().HasForeignKey(p => p.PlotId).IsRequired();
    });
}

/// <summary>A root keyed by an array, holding no children: none of the child-row rules applies.</summary>
public sealed class Grid : IAggregateRoot
{
    public int[] Id { get; private set; } = [];

    public string Tenant { get; private set; } = "";

    public string Name { get; private set; } = "";

    public static Grid At(int[] id, string tenant) => new() { Id = id, Tenant = tenant, Name = "grid" };

    public void Rename(string name) => Name = name;
}

public class ArrayRootDb(DbContextOptions options) : DbContext(options)
{
    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder) => configurationBuilder.AddLeveeConventions();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.AddLeveeAudit();
        modelBuilder.Entity<Grid>(e =>
        {
            e.ToTable("grids");
            e.Property(g => g.Id).HasColumnName("id");
            e.Property(g => g.Tenant).HasColumnName("tenant");
            e.Property(g => g.Name).HasColumnName("name");
        });
    }
}

public sealed class Scorecard : IAggregateRoot
{
    public long Id { get; private set; }

    public List<Mark> Marks { get; private set; } = [];
}

public sealed class Mark
{
    public Guid Id { get; private set; }

    public long TallyId { get; private set; }
}

/// <summary>A tally whose only column is its identity: nothing of its row the app may set to itself.</summary>
public sealed class IdentityOnlyRootDb(DbContextOptions options) : DbContext(options)
{
    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder) => configurationBuilder.AddLeveeConventions();

    protected override void OnModelCreating(ModelBuilder modelBuilder) =>
        modelBuilder.Entity<Scorecard>().HasMany(t => t.Marks).WithOne().HasForeignKey(m => m.TallyId).IsRequired();
}

public sealed class Book<TKey> : IAggregateRoot
{
    public Guid Id { get; private set; }

    public string Tenant { get; private set; } = "";

    public List<Page<TKey>> Pages { get; private set; } = [];
}

public sealed class Page<TKey>
{
    public TKey Id { get; private set; } = default!;

    public Guid BookId { get; private set; }
}

public readonly record struct PageId(Guid Value);

public abstract class PagesDb<TKey>(DbContextOptions options) : DbContext(options)
{
    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder) => configurationBuilder.AddLeveeConventions();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Book<TKey>>().HasMany(b => b.Pages).WithOne().HasForeignKey(p => p.BookId).IsRequired();
        Keyed(modelBuilder.Entity<Page<TKey>>());
    }

    protected virtual void Keyed(Microsoft.EntityFrameworkCore.Metadata.Builders.EntityTypeBuilder<Page<TKey>> page)
    {
    }
}

public sealed class IntPagesDb(DbContextOptions options) : PagesDb<int>(options);

public sealed class LongPagesDb(DbContextOptions options) : PagesDb<long>(options);

public sealed class TextPagesDb(DbContextOptions options) : PagesDb<string>(options);

public sealed class TimedPagesDb(DbContextOptions options) : PagesDb<DateTimeOffset>(options);

public sealed class TypedPagesDb(DbContextOptions options) : PagesDb<PageId>(options)
{
    protected override void Keyed(Microsoft.EntityFrameworkCore.Metadata.Builders.EntityTypeBuilder<Page<PageId>> page) =>
        page.Property(p => p.Id).HasConversion(id => id.Value, value => new PageId(value));
}

public sealed class Ward : IAggregateRoot
{
    public Guid Id { get; private set; }

    public string Name { get; private set; } = "";

    public List<WardBadge> Badges { get; private set; } = [];
}

/// <summary>A child keyed by a value marked personal: its key is what the audit names it by.</summary>
public sealed class WardBadge
{
    [Personal]
    public Guid Id { get; private set; }

    public Guid WardId { get; private set; }
}

public sealed class MarkedChildKeyDb(DbContextOptions options) : DbContext(options)
{
    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder) => configurationBuilder.AddLeveeConventions();

    protected override void OnModelCreating(ModelBuilder modelBuilder) =>
        modelBuilder.Entity<Ward>().HasMany(w => w.Badges).WithOne().HasForeignKey(b => b.WardId).IsRequired();
}

/// <summary>A root keyed by a value marked personal: the audit names the aggregate by it.</summary>
public sealed class Patient : IAggregateRoot
{
    [Personal]
    public Guid Id { get; private set; }

    public string Name { get; private set; } = "";
}

public sealed class MarkedRootKeyDb(DbContextOptions options) : DbContext(options)
{
    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder) => configurationBuilder.AddLeveeConventions();

    protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.Entity<Patient>();
}

/// <summary>A root keyed by text, holding children: the audit would keep its children's changes under no aggregate.</summary>
public sealed class Album : IAggregateRoot
{
    public string Id { get; private set; } = "";

    public string Tenant { get; private set; } = "";

    public List<Track> Tracks { get; private set; } = [];
}

public sealed class Track
{
    public Guid Id { get; private set; }

    public string AlbumId { get; private set; } = "";
}

public class TextRootDb(DbContextOptions options) : DbContext(options)
{
    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder) => configurationBuilder.AddLeveeConventions();

    protected override void OnModelCreating(ModelBuilder modelBuilder) =>
        modelBuilder.Entity<Album>().HasMany(a => a.Tracks).WithOne().HasForeignKey(t => t.AlbumId).IsRequired();
}

/// <summary>A Guid key kept in a text column: what the audit reads is the column, not the CLR type.</summary>
public sealed class GuidAsTextRootDb(DbContextOptions options) : InvoicesDb(options)
{
    protected override void Shape(ModelBuilder modelBuilder) => modelBuilder.Entity<Invoice>().Property(i => i.Id).HasColumnType("text");
}
