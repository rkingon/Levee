using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Levee.EntityFrameworkCore;

[Brief("Rows that belong to something above the tenant (an organization's members and vendor connections, read by each of its projects)",
    Shape = "The scope stays the partition's (project:mode). One table names each partition's parent: EnableScopeParents(\"projects\", \"Id\", \"OrganizationId\"), after its own EnableScopeParentIsolation. Each parent's table is EnableScopeParentIsolation(table, \"OrganizationId\", \"uuid\"): that parent's partitions alone read its rows, only platform operations write them, so a query needs no filter. Never ShareAcrossScopes for one organization's rows, nor each handler filtering by its id.",
    Index = "`EnableScopeParents` and `EnableScopeParentIsolation`, in a migration",
    Doc = "docs/postgres.md#Setup, as the owner")]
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
    public static MigrationBuilder EnableScopeIsolation(this MigrationBuilder migrationBuilder, string table, string column, string columnType = "text",
        string schema = "public")
    {
        ArgumentNullException.ThrowIfNull(migrationBuilder);
        migrationBuilder.Sql(LeveeSchema.Isolation(table, column, columnType, schema));
        return migrationBuilder;
    }

    /// <summary>
    /// <see cref="LeveeSchema.PartitionIsolation"/>: <paramref name="table"/> shared by every subscope of the partition its
    /// <paramref name="column"/> names (a tenant's connections, read in its live and test modes alike).
    /// </summary>
    public static MigrationBuilder EnableScopePartitionIsolation(this MigrationBuilder migrationBuilder, string table, string column, string columnType = "text",
        string schema = "public")
    {
        ArgumentNullException.ThrowIfNull(migrationBuilder);
        migrationBuilder.Sql(LeveeSchema.PartitionIsolation(table, column, columnType, schema));
        return migrationBuilder;
    }

    /// <summary>
    /// <see cref="LeveeSchema.ParentIsolation"/>: <paramref name="table"/> a parent's own rows (an organization's members),
    /// read by every partition whose parent <paramref name="column"/> names, written by the platform alone.
    /// </summary>
    public static MigrationBuilder EnableScopeParentIsolation(this MigrationBuilder migrationBuilder, string table, string column, string columnType = "text",
        string schema = "public")
    {
        ArgumentNullException.ThrowIfNull(migrationBuilder);
        migrationBuilder.Sql(LeveeSchema.ParentIsolation(table, column, columnType, schema));
        return migrationBuilder;
    }

    /// <summary>
    /// <see cref="LeveeSchema.ScopeParents"/>: <paramref name="table"/> names each partition's parent, a row per partition
    /// (a project, in <paramref name="partitionColumn"/>, under its organization, in <paramref name="parentColumn"/>). After
    /// the table's own <see cref="EnableScopeParentIsolation"/>.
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
    /// own model: built with its constructor that takes its options, as EF's tools do, and no connection. In the migration that
    /// creates an aggregate's tables, or a child table, or renames one of their columns.
    /// </summary>
    public static MigrationBuilder HoldAggregates<TContext>(this MigrationBuilder migrationBuilder, string schema = "public")
        where TContext : DbContext
    {
        ArgumentNullException.ThrowIfNull(migrationBuilder);
        var options = new DbContextOptionsBuilder<TContext>().UseNpgsql().Options;
        using var db = typeof(TContext).GetConstructor([typeof(DbContextOptions<TContext>)]) is { } made
            ? (TContext)made.Invoke([options])
            : throw new InvalidOperationException(PostgresChecks.HoldUnbuildable.Format(typeof(TContext).Name));
        migrationBuilder.Sql(LeveeSchema.HoldAggregates(db.Model, schema));
        return migrationBuilder;
    }

    public static MigrationBuilder MakeAppendOnly(this MigrationBuilder migrationBuilder, string table, string schema = "public")
    {
        ArgumentNullException.ThrowIfNull(migrationBuilder);
        migrationBuilder.Sql(LeveeSchema.AppendOnly(table, schema));
        return migrationBuilder;
    }
}
