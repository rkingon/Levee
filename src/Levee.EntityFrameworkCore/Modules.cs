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
    public Type Model { get; } = model;
}

/// <summary>Generated: one per module the assembly's <c>MapModules()</c> applies, naming that module's mapping type.</summary>
[AttributeUsage(AttributeTargets.Assembly, AllowMultiple = true)]
[System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
public sealed class LeveeMapsModuleAttribute(Type model) : Attribute
{
    public Type Model { get; } = model;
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
        if (body is not MemberExpression { Member: { } member } || member.DeclaringType?.IsAssignableFrom(typeof(T)) != true)
        {
            throw new ArgumentException($"HasScopeIsolation takes the property its table's scope is in, as e => e.Tenant; {column} isn't one.", nameof(column));
        }
        var property = entity.Property(member.Name).Metadata;
        var stored = property.GetValueConverter()?.ProviderClrType ?? property.ClrType;
        if (stored != typeof(string) && stored != typeof(Guid))
        {
            throw new InvalidOperationException(PostgresChecks.ScopeColumnType.Format(typeof(T).Name, property.Name, stored.Name));
        }
        entity.Metadata.SetAnnotation(DeclaredIsolation.Annotation, property.Name);
        return entity;
    }
}

/// <summary>Each table a model declares one scope's (<see cref="LeveeIsolationExtensions.HasScopeIsolation"/>), as its columns map.</summary>
internal static class DeclaredIsolation
{
    public const string Annotation = "Levee:ScopeIsolation";

    public static IEnumerable<(IReadOnlyEntityType Type, string Table, string Column, string ColumnType)> Of(IReadOnlyModel model) =>
        model.GetEntityTypes()
            .Where(e => e.FindAnnotation(Annotation)?.Value is string && e.GetTableName() is not null)
            .Select(e =>
            {
                var property = e.FindProperty((string)e.FindAnnotation(Annotation)!.Value!)
                    ?? throw new InvalidOperationException($"{e.DisplayName()} declares its scope in {e.FindAnnotation(Annotation)!.Value}, which it doesn't map.");
                var table = StoreObjectIdentifier.Table(e.GetTableName()!, e.GetSchema());
                var relation = e.GetSchema() is { } schema ? $"{schema}.{table.Name}" : table.Name;
                // A string compares as text, never cast to a bounded varchar, which would truncate the scope and admit another tenant's.
                var stored = property.GetValueConverter()?.ProviderClrType ?? property.ClrType;
                var type = stored == typeof(string) ? "text" : stored == typeof(Guid) ? "uuid"
                    : throw new InvalidOperationException(PostgresChecks.ScopeColumnType.Format(e.DisplayName(), property.Name, stored.Name));
                return (e, relation, property.GetColumnName(table)!, type);
            })
            .OrderBy(t => t.Item2, StringComparer.Ordinal);
}
