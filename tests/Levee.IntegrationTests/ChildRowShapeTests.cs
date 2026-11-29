using Levee.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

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
        { nameof(SingleChildDb), "Invoice.Summary navigates to one LineNote, an entity, from an aggregate root" },
        { nameof(StrayChildDb), "Line is deleted with Invoice (a cascade key) but isn't one of its child rows" },
    };

    [Theory]
    [MemberData(nameof(Shapes))]
    public void A_child_row_is_mapped_in_one_shape(string context, string? refused)
    {
        using var db = (DbContext)Activator.CreateInstance(typeof(ChildRowShapeTests).Assembly.GetType($"Levee.IntegrationTests.{context}")!,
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
