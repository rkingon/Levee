using Microsoft.EntityFrameworkCore.Migrations;

namespace Levee.EntityFrameworkCore;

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

    /// <summary>In the migration that creates <paramref name="table"/>: see <see cref="LeveeSchema.Shared"/>.</summary>
    public static MigrationBuilder ShareAcrossScopes(this MigrationBuilder migrationBuilder, string table, string schema = "public")
    {
        ArgumentNullException.ThrowIfNull(migrationBuilder);
        migrationBuilder.Sql(LeveeSchema.Shared(table, schema));
        return migrationBuilder;
    }

    public static MigrationBuilder MakeAppendOnly(this MigrationBuilder migrationBuilder, string table, string schema = "public")
    {
        ArgumentNullException.ThrowIfNull(migrationBuilder);
        migrationBuilder.Sql(LeveeSchema.AppendOnly(table, schema));
        return migrationBuilder;
    }
}
