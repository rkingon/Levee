using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Levee.EntityFrameworkCore;

[Brief("Rows belonging above the tenant (an organization's members, read by each of its projects)",
    Shape = "Each parent's table EnableScopeParentIsolation(table, \"OrganizationId\"); the partitions' table, after its own policy (EnableScopePartitionReadOnly, say), EnableScopeParents(\"projects\", \"Id\", \"OrganizationId\"); the scope stays the partition's. Never ShareAcrossScopes for an organization's rows, nor a handler filtering by it.",
    Index = "`EnableScopeParents` and `EnableScopeParentIsolation`, in a migration",
    Doc = "docs/postgres.md#A parent's rows, read by its partitions")]
[Brief("Rows the platform decides for a partition (its plan, its limits), which the partition only reads",
    Shape = "migrationBuilder.EnableScopePartitionReadOnly(table, column): every subscope of the partition reads its rows, no other partition does, and only a platform operation writes them. Never a check in the handler.",
    Index = "`EnableScopePartitionReadOnly`, in a migration",
    Doc = "docs/postgres.md#Read by a partition, written by the platform")]
[Brief("An organization's own rows its members change",
    Shape = "migrationBuilder.EnableScopeParentWrites(table, \"OrganizationId\") on the organization's table; an [Operation(..., Level = ScopeLevel.Parent, Effects = Effects.Write)] on an IParentScopedOperation input writes it, its role there granting the access. Never a platform write sent as the member.",
    Index = "`EnableScopeParentWrites`, a write at `Level = ScopeLevel.Parent`",
    Doc = "docs/security.md#An organization's own rows")]
[Brief("Rows a closed tenant leaves (kept for the law or a dispute, or removed with it)",
    Shape = "In the migration that makes each table held to a scope, after its isolation: migrationBuilder.KeepAfterEnding(table, \"<why it's kept>\", KeptFor.Days(<days>)) (KeptFor.Ever for no end) or migrationBuilder.RemoveAtEnding(table); the write declaring EndsPartition = true calls IMemberships.EndAsync and removes the rest itself. Never a table left undeclared with rows, which fails the ending.",
    Index = "`KeepAfterEnding` / `RemoveAtEnding`, in a migration",
    Doc = "docs/postgres.md#Rows when a partition ends")]
public static class LeveeMigrationBuilderExtensions
{
    /// <summary>
    /// In the app's first migration: <see cref="LeveeSchema.Create"/>, whether or not the database has Levee's schema already
    /// (<c>dotnet levee dev</c> makes it before the app has a migration).
    /// </summary>
    public static MigrationBuilder AddLeveeSchema(this MigrationBuilder migrationBuilder, string schema = "public")
    {
        ArgumentNullException.ThrowIfNull(migrationBuilder);
        migrationBuilder.Sql(LeveeSchema.Create(schema));
        return migrationBuilder;
    }

    /// <summary>For an installation from an earlier release: <see cref="LeveeSchema.Upgrade"/>.</summary>
    public static MigrationBuilder UpgradeLeveeSchema(this MigrationBuilder migrationBuilder, string schema = "public")
    {
        ArgumentNullException.ThrowIfNull(migrationBuilder);
        migrationBuilder.Sql(LeveeSchema.Upgrade(schema));
        return migrationBuilder;
    }

    /// <summary>In the migration that creates <paramref name="table"/>: see <see cref="LeveeSchema.Isolation"/>.</summary>
    public static MigrationBuilder EnableScopeIsolation(this MigrationBuilder migrationBuilder, string table, string column, string schema = "public")
    {
        ArgumentNullException.ThrowIfNull(migrationBuilder);
        migrationBuilder.Sql(LeveeSchema.Isolation(table, column, schema));
        return migrationBuilder;
    }

    /// <summary>
    /// Every table the migration's own target model declares one scope's (<see cref="LeveeIsolationExtensions.HasScopeIsolation"/>,
    /// a module's mapping or the app's): row-level security on its declared column, as <see cref="EnableScopeIsolation(MigrationBuilder, string, string, string)"/>
    /// writes it, its policy replaced where it had one; then each table it declares held by holder
    /// (<see cref="LeveeIsolationExtensions.HasScopeHolderIsolation"/>), as <see cref="EnableScopeHolderIsolation"/> writes it. Read from the model EF wrote beside the migration, so a migration
    /// replayed later installs what was declared when it was written. <c>migrationBuilder.EnableDeclaredIsolation(TargetModel)</c>,
    /// in the migration that adds such a table or changes its declaration.
    /// </summary>
    public static MigrationBuilder EnableDeclaredIsolation(this MigrationBuilder migrationBuilder, IModel targetModel, string schema = "public")
    {
        ArgumentNullException.ThrowIfNull(migrationBuilder);
        ArgumentNullException.ThrowIfNull(targetModel);
        // A migration with no Designer has an empty target model, not none.
        if (!targetModel.GetEntityTypes().Any())
        {
            throw new InvalidOperationException(PostgresChecks.IsolationUntargeted.Format(schema));
        }
        if (LeveeSchema.DeclaredIsolation(targetModel, schema) is { Length: > 0 } sql)
        {
            migrationBuilder.Sql(sql);
        }
        return migrationBuilder;
    }

    /// <summary>
    /// Every table the migration's own target model declares searched (<see cref="LeveeSearchExtensions.HasSearch"/>), installed as
    /// declared: Levee's tables of its words and identifiers, out of the model, kept in step by triggers in every writer's
    /// transaction, filled here when the table is small (a larger one by <see cref="LeveeSchema.FillSearch"/> after the
    /// migrations); its declaration or its isolation changed, its words made again; and every table the model maps and no longer
    /// declares searched keeping none of them. A table the model doesn't map is another model's, and left as it is. Only a table one scope's alone (<see cref="EnableScopeIsolation(MigrationBuilder, string, string, string)"/>)
    /// is searched. <c>migrationBuilder.EnableDeclaredSearch(TargetModel)</c>, in the migration that adds or changes a declaration,
    /// after the table's isolation: <c>dotnet ef migrations add</c> writes it there, last in Up, wherever what a search installs
    /// changed (Levee's design-time services, named in the app's projects by Levee.EntityFrameworkCore's build).
    /// </summary>
    public static MigrationBuilder EnableDeclaredSearch(this MigrationBuilder migrationBuilder, IModel targetModel, string schema = "public")
    {
        ArgumentNullException.ThrowIfNull(migrationBuilder);
        ArgumentNullException.ThrowIfNull(targetModel);
        // A migration with no Designer has an empty target model, not none.
        if (!targetModel.GetEntityTypes().Any())
        {
            throw new InvalidOperationException(SearchChecks.SearchUntargeted.Format(schema));
        }
        migrationBuilder.Sql(LeveeSchema.DeclaredSearch(targetModel, schema));
        return migrationBuilder;
    }

    /// <summary>
    /// <see cref="LeveeSchema.PartitionIsolation"/>: <paramref name="table"/> shared by every subscope of the partition its
    /// <paramref name="column"/> names (a tenant's connections, read in its live and test modes alike).
    /// </summary>
    public static MigrationBuilder EnableScopePartitionIsolation(this MigrationBuilder migrationBuilder, string table, string column, string schema = "public")
    {
        ArgumentNullException.ThrowIfNull(migrationBuilder);
        migrationBuilder.Sql(LeveeSchema.PartitionIsolation(table, column, schema));
        return migrationBuilder;
    }

    /// <summary>
    /// <see cref="LeveeSchema.HolderIsolation"/>: <paramref name="table"/>'s rows held by the holder its <paramref name="column"/>
    /// names (an agent's, a source's) inside the scope its own isolation holds it to, run after that isolation.
    /// </summary>
    public static MigrationBuilder EnableScopeHolderIsolation(this MigrationBuilder migrationBuilder, string table, string column, string schema = "public")
    {
        ArgumentNullException.ThrowIfNull(migrationBuilder);
        migrationBuilder.Sql(LeveeSchema.HolderIsolation(table, column, schema));
        return migrationBuilder;
    }

    /// <summary>
    /// <see cref="LeveeSchema.PartitionReadOnly"/>: <paramref name="table"/> read by every subscope of the partition its
    /// <paramref name="column"/> names (a project's own row, its plan), written by the platform alone.
    /// </summary>
    public static MigrationBuilder EnableScopePartitionReadOnly(this MigrationBuilder migrationBuilder, string table, string column, string schema = "public")
    {
        ArgumentNullException.ThrowIfNull(migrationBuilder);
        migrationBuilder.Sql(LeveeSchema.PartitionReadOnly(table, column, schema));
        return migrationBuilder;
    }

    /// <summary>
    /// <see cref="LeveeSchema.ParentIsolation"/>: <paramref name="table"/> a parent's own rows (an organization's members),
    /// read by every partition whose parent <paramref name="column"/> names, written by the platform alone.
    /// </summary>
    public static MigrationBuilder EnableScopeParentIsolation(this MigrationBuilder migrationBuilder, string table, string column, string schema = "public")
    {
        ArgumentNullException.ThrowIfNull(migrationBuilder);
        migrationBuilder.Sql(LeveeSchema.ParentIsolation(table, column, schema));
        return migrationBuilder;
    }

    /// <summary>
    /// <see cref="LeveeSchema.ParentWrites"/>: <paramref name="table"/> a parent's own rows its members write (an organization's
    /// profile), read as <see cref="EnableScopeParentIsolation"/>'s are, written by a member's write at the parent's level and
    /// by the platform.
    /// </summary>
    public static MigrationBuilder EnableScopeParentWrites(this MigrationBuilder migrationBuilder, string table, string column, string schema = "public")
    {
        ArgumentNullException.ThrowIfNull(migrationBuilder);
        migrationBuilder.Sql(LeveeSchema.ParentWrites(table, column, schema));
        return migrationBuilder;
    }

    /// <summary>
    /// <see cref="LeveeSchema.ScopeParents"/>: <paramref name="table"/> names each partition's parent, a row per partition
    /// (a project, in <paramref name="partitionColumn"/>, under its organization, in <paramref name="parentColumn"/>). After
    /// the table's own policy, one only the platform writes: <see cref="EnableScopePartitionReadOnly"/>,
    /// <see cref="EnableScopeParentIsolation"/> or <see cref="ShareAcrossScopes"/>; or <see cref="EnableScopeParentWrites"/> on its
    /// parent column, whose members change a partition's other columns and never its parent.
    /// </summary>
    public static MigrationBuilder EnableScopeParents(this MigrationBuilder migrationBuilder, string table, string partitionColumn, string parentColumn,
        string schema = "public")
    {
        ArgumentNullException.ThrowIfNull(migrationBuilder);
        migrationBuilder.Sql(LeveeSchema.ScopeParents(table, partitionColumn, parentColumn, schema));
        return migrationBuilder;
    }

    /// <summary>In the migration that creates a child table, after its isolation: see <see cref="LeveeSchema.ChildOf"/>.</summary>
    public static MigrationBuilder HoldChildToRoot(this MigrationBuilder migrationBuilder, string table, string key, string root, string rootKey, string column)
    {
        ArgumentNullException.ThrowIfNull(migrationBuilder);
        migrationBuilder.Sql(LeveeSchema.ChildOf(table, key, root, rootKey, column));
        return migrationBuilder;
    }

    /// <summary>
    /// In the migration EF writes for an entity's <see cref="LeveeFeedExtensions.HasFeed"/>, after the table or its column:
    /// see <see cref="LeveeSchema.Feed"/>.
    /// </summary>
    public static MigrationBuilder EnableFeed(this MigrationBuilder migrationBuilder, string table, string key, string schema = "public")
    {
        ArgumentNullException.ThrowIfNull(migrationBuilder);
        migrationBuilder.Sql(LeveeSchema.Feed(table, key, schema));
        return migrationBuilder;
    }

    /// <summary>In the migration that creates <paramref name="table"/>: see <see cref="LeveeSchema.Shared"/>.</summary>
    public static MigrationBuilder ShareAcrossScopes(this MigrationBuilder migrationBuilder, string table, string schema = "public")
    {
        ArgumentNullException.ThrowIfNull(migrationBuilder);
        migrationBuilder.Sql(LeveeSchema.Shared(table, schema));
        return migrationBuilder;
    }

    /// <summary>In the migration that creates <paramref name="table"/>: see <see cref="LeveeSchema.PlatformOnly"/>.</summary>
    public static MigrationBuilder EnablePlatformOnly(this MigrationBuilder migrationBuilder, string table, string schema = "public")
    {
        ArgumentNullException.ThrowIfNull(migrationBuilder);
        migrationBuilder.Sql(LeveeSchema.PlatformOnly(table, schema));
        return migrationBuilder;
    }

    /// <summary>
    /// <see cref="LeveeSchema.HoldAggregates"/> for every aggregate <typeparamref name="TContext"/> maps, read from the context's
    /// own model, made with no connection: by the design-time factory in its assembly (<c>CreateDbContext</c>, given no
    /// arguments), configured as the app configures its provider, its plugins included; or else by its constructor that takes
    /// its options, on the bare provider. In the migration that creates an aggregate's tables, or a child table, or renames one
    /// of their columns.
    /// </summary>
    public static MigrationBuilder HoldAggregates<TContext>(this MigrationBuilder migrationBuilder, string schema = "public")
        where TContext : DbContext
    {
        ArgumentNullException.ThrowIfNull(migrationBuilder);
        IModel model;
        if (DesignTime<TContext>() is { } factory)
        {
            using var made = factory.CreateDbContext([]);
            model = made.Model;
        }
        else
        {
            model = Bare<TContext>();
        }
        migrationBuilder.Sql(LeveeSchema.HoldAggregates(model, schema));
        return migrationBuilder;
    }

    private static IModel Bare<TContext>()
        where TContext : DbContext
    {
        var options = new DbContextOptionsBuilder<TContext>().UseNpgsql().Options;
        using var db = typeof(TContext).GetConstructor([typeof(DbContextOptions<TContext>)]) is { } constructor
            ? (TContext)constructor.Invoke([options])
            : throw new InvalidOperationException(PostgresChecks.HoldUnbuildable.Format(typeof(TContext).Name));
        try
        {
            return db.Model;
        }
        // A bare provider maps no type a plugin does (pgvector's Vector).
        catch (InvalidOperationException unbuilt)
        {
            throw new InvalidOperationException(PostgresChecks.HoldModelUnbuilt.Format(typeof(TContext).Name, unbuilt.Message), unbuilt);
        }
    }

    /// <summary>The context's own design-time factory, in its assembly: one for a context derived from it makes another model.</summary>
    private static IDesignTimeDbContextFactory<TContext>? DesignTime<TContext>()
        where TContext : DbContext
    {
        Type?[] types;
        try
        {
            types = typeof(TContext).Assembly.GetTypes();
        }
        catch (System.Reflection.ReflectionTypeLoadException partly)
        {
            types = partly.Types;
        }
        var found = types.OfType<Type>()
            .Where(t => t is { IsClass: true, IsAbstract: false, ContainsGenericParameters: false } && t.GetInterfaces().Contains(typeof(IDesignTimeDbContextFactory<TContext>)))
            .ToList();
        return found switch
        {
            [] => null,
            [var one] => (IDesignTimeDbContextFactory<TContext>)Activator.CreateInstance(one, nonPublic: true)!,
            _ => throw new InvalidOperationException(PostgresChecks.HoldFactories.Format(typeof(TContext).Name, string.Join(", ", found.Select(t => t.Name)))),
        };
    }

    /// <summary>
    /// <see cref="LeveeSchema.KeepAfterEnding"/>: <paramref name="table"/>'s rows of an ended partition kept, for
    /// <paramref name="reason"/>, <paramref name="period"/> after the ending (<see cref="KeptFor.Ever"/> for no end).
    /// </summary>
    public static MigrationBuilder KeepAfterEnding(this MigrationBuilder migrationBuilder, string table, string reason, KeptFor period, string schema = "public")
    {
        ArgumentNullException.ThrowIfNull(migrationBuilder);
        migrationBuilder.Sql(LeveeSchema.KeepAfterEnding(table, reason, period, schema));
        return migrationBuilder;
    }

    /// <summary><see cref="LeveeSchema.RemoveAtEnding"/>: <paramref name="table"/>'s rows of an ended partition removed as its ending finishes.</summary>
    public static MigrationBuilder RemoveAtEnding(this MigrationBuilder migrationBuilder, string table, string schema = "public")
    {
        ArgumentNullException.ThrowIfNull(migrationBuilder);
        migrationBuilder.Sql(LeveeSchema.RemoveAtEnding(table, schema));
        return migrationBuilder;
    }

    public static MigrationBuilder MakeAppendOnly(this MigrationBuilder migrationBuilder, string table, string schema = "public")
    {
        ArgumentNullException.ThrowIfNull(migrationBuilder);
        migrationBuilder.Sql(LeveeSchema.AppendOnly(table, schema));
        return migrationBuilder;
    }
}
