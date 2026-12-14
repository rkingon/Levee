using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Levee.EntityFrameworkCore;

/// <summary>
/// A module's part of the app's model, in the module's Adapters project: <c>internal static void Map(ModelBuilder modelBuilder)</c>,
/// mapping the module's records as the app's context maps its own. The app's context applies it with
/// <c>modelBuilder.MapModules()</c> in its <c>OnModelCreating</c>, its project referencing the module's Adapters, so every
/// model of the context (the Host's, the Tool's, <c>dotnet ef</c>'s, <c>HoldAggregates</c>') has it.
/// </summary>
[AttributeUsage(AttributeTargets.Method, Inherited = false)]
[Brief("A module of the app's own whose records are tables in the app's database",
    Shape = "In the module's Adapters, [ModuleModel] internal static void Map(ModelBuilder modelBuilder), each table's isolation declared on its mapping (HasScopeIsolation); its repositories take DbContext. The app's context's project references the module's Adapters, and its OnModelCreating calls modelBuilder.MapModules(). Never a second context, a model customizer, or the module naming the app's context.",
    Index = "`[ModuleModel]`, applied by `modelBuilder.MapModules()`",
    Doc = "docs/postgres.md#A module's tables")]
public sealed class ModuleModelAttribute : Attribute;

/// <summary>Generated: the module's mapping, on its Adapters assembly, naming the type whose <c>Map(ModelBuilder)</c> applies it.</summary>
[AttributeUsage(AttributeTargets.Assembly, AllowMultiple = true)]
[System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
public sealed class LeveeModuleModelAttribute(Type model) : Attribute
{
    internal Type Model { get; } = model;
}

/// <summary>Generated: one per module the assembly's <c>MapModules()</c> applies, naming that module's mapping type.</summary>
[AttributeUsage(AttributeTargets.Assembly, AllowMultiple = true)]
[System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
public sealed class LeveeMapsModuleAttribute(Type model) : Attribute
{
    internal Type Model { get; } = model;
}

public static class LeveeIsolationExtensions
{
    /// <summary>
    /// Declares the entity's table one scope's, by <paramref name="column"/>: what <see cref="LeveeMigrationBuilderExtensions.EnableDeclaredIsolation"/>
    /// installs from a migration's target model, and what the Host's start holds the table's policy to.
    /// </summary>
    public static EntityTypeBuilder<T> HasScopeIsolation<T>(this EntityTypeBuilder<T> entity, Expression<Func<T, object?>> column)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(entity);
        ArgumentNullException.ThrowIfNull(column);
        var body = column.Body is UnaryExpression { NodeType: ExpressionType.Convert } convert ? convert.Operand : column.Body;
        if (body is not MemberExpression { Member: { } member, Expression: ParameterExpression } || member.DeclaringType?.IsAssignableFrom(typeof(T)) != true)
        {
            throw new ArgumentException($"HasScopeIsolation takes the property its table's scope is in, as e => e.Tenant; {column} isn't one.", nameof(column));
        }
        var property = entity.Property(member.Name).Metadata;
        DeclaredIsolation.ColumnType(property, typeof(T).Name);
        entity.Metadata.SetAnnotation(DeclaredIsolation.Annotation, property.Name);
        return entity;
    }

    /// <summary>
    /// Declares the entity's table held by holder inside its scope, by <paramref name="column"/> (a string or a Guid, null for a row
    /// no holder holds): what <see cref="LeveeMigrationBuilderExtensions.EnableDeclaredIsolation"/> installs after the table's
    /// scope (<see cref="LeveeMigrationBuilderExtensions.EnableScopeHolderIsolation"/>), and what the Host's start holds it to.
    /// </summary>
    public static EntityTypeBuilder<T> HasScopeHolderIsolation<T>(this EntityTypeBuilder<T> entity, Expression<Func<T, object?>> column)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(entity);
        ArgumentNullException.ThrowIfNull(column);
        var body = column.Body is UnaryExpression { NodeType: ExpressionType.Convert } convert ? convert.Operand : column.Body;
        if (body is not MemberExpression { Member: { } member, Expression: ParameterExpression } || member.DeclaringType?.IsAssignableFrom(typeof(T)) != true)
        {
            throw new ArgumentException($"HasScopeHolderIsolation takes the property its table's holder is in, as e => e.Holder; {column} isn't one.", nameof(column));
        }
        var property = entity.Property(member.Name).Metadata;
        DeclaredIsolation.ColumnType(property, typeof(T).Name, nullable: true);
        entity.Metadata.SetAnnotation(DeclaredHolders.Annotation, property.Name);
        return entity;
    }
}

/// <summary>Each table a model declares held by holder (<see cref="LeveeIsolationExtensions.HasScopeHolderIsolation"/>), as its columns map.</summary>
internal static class DeclaredHolders
{
    public const string Annotation = "Levee:HolderIsolation";

    public static IEnumerable<(IReadOnlyEntityType Type, string Table, string Column, string ColumnType)> Of(IReadOnlyModel model) =>
        DeclaredIsolation.Of(model, Annotation);
}

/// <summary>Each table a model declares one scope's (<see cref="LeveeIsolationExtensions.HasScopeIsolation"/>), as its columns map.</summary>
internal static class DeclaredIsolation
{
    public const string Annotation = "Levee:ScopeIsolation";

    public static IEnumerable<(IReadOnlyEntityType Type, string Table, string Column, string ColumnType)> Of(IReadOnlyModel model) => Of(model, Annotation);

    /// <summary>Each table whose entity carries <paramref name="annotation"/>, naming the property its key is in.</summary>
    internal static IEnumerable<(IReadOnlyEntityType Type, string Table, string Column, string ColumnType)> Of(IReadOnlyModel model, string annotation) =>
        model.GetEntityTypes()
            .Where(e => e.FindAnnotation(annotation)?.Value is string && e.GetTableName() is not null)
            .Select(e =>
            {
                var property = e.FindProperty((string)e.FindAnnotation(annotation)!.Value!)
                    ?? throw new InvalidOperationException($"{e.DisplayName()} declares its {(annotation == Annotation ? "scope" : "holder")} in {e.FindAnnotation(annotation)!.Value}, which it doesn't map.");
                var table = StoreObjectIdentifier.Table(e.GetTableName()!, e.GetSchema());
                var relation = e.GetSchema() is { } schema ? $"{schema}.{table.Name}" : table.Name;
                return (e, relation, property.GetColumnName(table)!, ColumnType(property, e.DisplayName(), nullable: annotation != Annotation));
            })
            .OrderBy(t => t.Item2, StringComparer.Ordinal);

    /// <summary>
    /// The type the scope is compared as: a string as text, never cast to a bounded varchar, which would truncate the scope and
    /// admit another tenant's; a Guid as uuid; nothing else holds a scope.
    /// </summary>
    /// <param name="nullable">A holder's column, whose null is a row no holder holds; a scope's holds every row to one.</param>
    public static string ColumnType(IReadOnlyProperty property, string owner, bool nullable = false)
    {
        // HasConversion<T>() names the provider's type alone, its converter found only once the store's mapping is.
        var stored = property.GetValueConverter()?.ProviderClrType ?? property.GetProviderClrType() ?? property.ClrType;
        stored = nullable ? Nullable.GetUnderlyingType(stored) ?? stored : stored;
        return stored == typeof(string) ? "text" : stored == typeof(Guid) ? "uuid"
            : throw new InvalidOperationException(nullable ? PostgresChecks.HolderColumnType.Format(owner, property.Name, stored.Name)
                : PostgresChecks.ScopeColumnType.Format(owner, property.Name, stored.Name));
    }
}
