using System.Reflection;
using System.Runtime.ExceptionServices;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Design;
using Microsoft.EntityFrameworkCore.Migrations.Operations;
using Microsoft.Extensions.DependencyInjection;

namespace Levee.EntityFrameworkCore;

/// <summary>
/// What <c>dotnet ef migrations add</c> runs of Levee's: where the declared searches changed since the snapshot, the line that
/// installs them (<see cref="LeveeMigrationBuilderExtensions.EnableDeclaredSearch"/>) written into the migration's Up. Named by
/// the <c>[DesignTimeServicesReference]</c> Levee's package adds to the app's projects.
/// </summary>
/// <remarks>
/// Only Up's scaffolding sees it: the differ is the scaffolder's own, so every other reader of the model's differences (an
/// app's <c>HasPendingModelChanges</c>, <c>Migrate</c>) is as EF has it. Nothing here names a type of EF's design package in
/// a signature or a field, so a Host without that package reflects over Levee.EntityFrameworkCore as before.
/// </remarks>
internal sealed class LeveeDesignTimeServices : IDesignTimeServices
{
    public void ConfigureDesignTimeServices(IServiceCollection serviceCollection)
    {
        ArgumentNullException.ThrowIfNull(serviceCollection);
        // Registered ahead of EF's own, which it adds only where none is; each wraps what it's given (the context's differ,
        // the generator an app's own design-time services registered), so theirs still run.
        serviceCollection.AddScoped(typeof(MigrationsScaffolderDependencies), Scaffolder);
        serviceCollection.AddSingleton(typeof(CSharpMigrationsGeneratorDependencies), Generator);
    }

    private static object Scaffolder(IServiceProvider services)
    {
        var dependencies = ActivatorUtilities.CreateInstance<MigrationsScaffolderDependencies>(services);
        return dependencies with { MigrationsModelDiffer = new SearchDiffer(dependencies.MigrationsModelDiffer, dependencies.Model) };
    }

    private static object Generator(IServiceProvider services)
    {
        var dependencies = ActivatorUtilities.CreateInstance<CSharpMigrationsGeneratorDependencies>(services);
        var writer = DispatchProxy.Create<ICSharpMigrationOperationGenerator, SearchLineWriter>();
        ((SearchLineWriter)(object)writer).Inner = dependencies.CSharpMigrationOperationGenerator;
        return dependencies with { CSharpMigrationOperationGenerator = writer };
    }
}

/// <summary>
/// The scaffolder's differ: EF's differences, and, in Up (the differences toward the model the migration is written for),
/// the line installing the declared searches wherever what they install changed.
/// </summary>
internal sealed class SearchDiffer(IMigrationsModelDiffer inner, IModel model) : IMigrationsModelDiffer
{
    public bool HasDifferences(IRelationalModel? source, IRelationalModel? target) => inner.HasDifferences(source, target);

    public IReadOnlyList<MigrationOperation> GetDifferences(IRelationalModel? source, IRelationalModel? target)
    {
        var operations = inner.GetDifferences(source, target);
        // Down's target is the snapshot's model, which the migration's TargetModel isn't: a line there would install Up's.
        if (target is null || !ReferenceEquals(target.Model, model) || SearchInstallation.Of(source).SequenceEqual(SearchInstallation.Of(target)))
        {
            return operations;
        }
        var created = operations.OfType<CreateTableOperation>().Select(o => o.Schema is null ? o.Name : $"{o.Schema}.{o.Name}").ToHashSet(StringComparer.Ordinal);
        var declared = SearchInstallation.Isolations(target.Model);
        var before = source is null ? new Dictionary<string, DeclaredHeld>() : SearchInstallation.Isolations(source.Model);
        // A searched table whose isolation this migration makes or changes: a search installs only once that isolation is
        // there, and reads the table's policy as it finds it.
        var isolated = Searches.Of(target.Model)
            .Where(s => created.Contains(s.Relation) || (declared.TryGetValue(s.Relation, out var now) && before.GetValueOrDefault(s.Relation) != now))
            .Select(s => new IsolatedSearch(s.Relation, created.Contains(s.Relation), declared.TryGetValue(s.Relation, out var held) ? held : null))
            .ToList();
        // Last: after the tables, columns and keys it reads, and after a new table's seed rows, which go in before its isolation.
        return [.. operations, new DeclaredSearchOperation(SearchInstallation.Schema(target.Model), isolated)];
    }
}

/// <summary>
/// A searched table whose isolation a migration's Up makes or changes, and the isolation its mapping declares, none where
/// it's written by hand.
/// </summary>
internal sealed record IsolatedSearch(string Table, bool Created, DeclaredHeld? Declared);

/// <summary>The isolation a table's mapping declares: its scope's column, and its holder's where it's held by holder.</summary>
internal sealed record DeclaredHeld(string? Scope, string? Holder);

/// <summary>
/// The line a migration's Up gets: <c>migrationBuilder.EnableDeclaredSearch(TargetModel)</c>, written by
/// <see cref="SearchLineWriter"/>, never run.
/// </summary>
internal sealed class DeclaredSearchOperation : MigrationOperation
{
    public DeclaredSearchOperation(string schema, IReadOnlyList<IsolatedSearch> isolated)
    {
        Schema = schema;
        Isolated = isolated;
        // EF writes a migration's usings from what its operations' annotations hold: this one, Levee.EntityFrameworkCore's.
        AddAnnotation("Levee:DeclaredSearch", new LeveeNamespace());
    }

    public string Schema { get; }

    public IReadOnlyList<IsolatedSearch> Isolated { get; }

    private sealed class LeveeNamespace;
}

/// <summary>
/// EF's C# writer of a migration's operations, every other one written by it as it would; the search's line written last,
/// after a comment for each searched table whose isolation Up makes or changes, saying it goes above. A proxy of EF's interface, so no type of Levee's implements one of EF's design package.
/// </summary>
internal class SearchLineWriter : DispatchProxy
{
    internal object Inner { get; set; } = null!;

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        ArgumentNullException.ThrowIfNull(targetMethod);
        ArgumentNullException.ThrowIfNull(args);
        // Generate(builderName, operations, builder): the interface's one method.
        if (args is not [string builderName, IReadOnlyList<MigrationOperation> operations, IndentedStringBuilder builder]
            || operations.OfType<DeclaredSearchOperation>().ToList() is not [var search])
        {
            return Call(targetMethod, args);
        }
        // Last, as SearchDiffer adds it after every operation of the differ it wraps.
        var others = operations.Where(o => o != search).ToList();
        if (others.Count > 0)
        {
            Call(targetMethod, [builderName, others, builder]);
            builder.AppendLine().AppendLine();
        }
        var schema = search.Schema == "public" ? "" : $", schema: \"{search.Schema}\"";
        foreach (var isolated in search.Isolated)
        {
            builder.AppendLine(isolated.Declared switch
            {
                null => $"// {isolated.Table} is searched and made here: its isolation goes above this line (migrationBuilder.EnableScopeIsolation(\"{isolated.Table}\", \"<YourScopeColumn>\"{schema})).",
                // A holder's policy beside the scope's is one Levee's search refuses, so it names that rather than a call that fails.
                { Holder: not null } =>
                    $"// {isolated.Table} is searched and held by holder (HasScopeHolderIsolation), which a search doesn't hold yet: the migration refuses it.",
                _ => $"// {isolated.Table} is searched and {(isolated.Created ? "made" : "its isolation changed")} here: its isolation goes above this line (migrationBuilder.EnableDeclaredIsolation(TargetModel{schema})).",
            });
        }
        // EF writes the usings first, from the operations' annotations; one an app's annotation generator filtered out leaves
        // the call qualified, so the file compiles either way.
        builder.Append(builder.ToString().Contains("using Levee.EntityFrameworkCore;", StringComparison.Ordinal)
            ? $"{builderName}.EnableDeclaredSearch(TargetModel{schema});"
            : $"global::Levee.EntityFrameworkCore.LeveeMigrationBuilderExtensions.EnableDeclaredSearch({builderName}, TargetModel{schema});");
        builder.Append(" // each table's search as its mapping declared it when this was written");
        return null;
    }

    private object? Call(MethodInfo method, object?[] args)
    {
        try
        {
            return method.Invoke(Inner, args);
        }
        catch (TargetInvocationException e) when (e.InnerException is { } thrown)
        {
            ExceptionDispatchInfo.Capture(thrown).Throw();
            throw;
        }
    }
}

/// <summary>
/// What <see cref="LeveeMigrationBuilderExtensions.EnableDeclaredSearch"/> would install for a model, compared as its installer
/// compares a generation: Levee's schema; each searched table, its declaration (fields, kinds, typos, key, columns), its key's
/// type and collation, each field's kind of type, and the scope or holder column its mapping declares. Two models alike here
/// install alike, so no line is written between them.
/// </summary>
internal static class SearchInstallation
{
    public static string Schema(IReadOnlyModel model) => model.FindEntityType(typeof(LeveeAuditRecord))?.GetSchema() ?? "public";

    public static IReadOnlyList<string> Of(IRelationalModel? relational)
    {
        if (relational is null)
        {
            return [];
        }
        var model = relational.Model;
        var searches = Searches.Of(model).ToList();
        if (searches.Count == 0)
        {
            return [];
        }
        var isolations = DeclaredIsolation.Of(model).Select(d => (d.Table, d.Column, Kind: "scope"))
            .Concat(DeclaredHolders.Of(model).Select(d => (d.Table, d.Column, Kind: "holder")))
            .ToList();
        return [$"schema={Schema(model)}", .. searches.Select(search =>
        {
            var table = relational.FindTable(search.Type.GetTableName()!, search.Type.GetSchema());
            var key = table?.FindColumn(search.Key);
            var fields = search.Fields.Select(f => Category(table?.FindColumn(f.Column)?.StoreType));
            // What the table's policy reads of the column (levee_search_isolation): its name, whether it's not null, and whether
            // it's text, compared bare, or cast to it.
            var held = isolations.Where(i => i.Table == search.Relation).Select(i =>
            {
                var column = table?.FindColumn(i.Column);
                return $"{i.Kind}={i.Column}:{string.Equals(column?.StoreType?.Trim(), "text", StringComparison.OrdinalIgnoreCase)}:{column?.IsNullable}";
            }).Distinct(StringComparer.Ordinal);
            return string.Join("|", [search.Relation, search.Definition, $"key={Canonical(key?.StoreType)} {key?.Collation}", string.Join(",", fields), .. held]);
        })];
    }

    /// <summary>Each table's declared isolation (HasScopeIsolation, HasScopeHolderIsolation), by its relation.</summary>
    public static IReadOnlyDictionary<string, DeclaredHeld> Isolations(IReadOnlyModel model)
    {
        // A table several entities map (a hierarchy) may declare it on each.
        var scopes = DeclaredIsolation.Of(model).DistinctBy(d => d.Table, StringComparer.Ordinal).ToDictionary(d => d.Table, d => d.Column, StringComparer.Ordinal);
        var holders = DeclaredHolders.Of(model).DistinctBy(d => d.Table, StringComparer.Ordinal).ToDictionary(d => d.Table, d => d.Column, StringComparer.Ordinal);
        return scopes.Keys.Union(holders.Keys, StringComparer.Ordinal)
            .ToDictionary(t => t, t => new DeclaredHeld(scopes.GetValueOrDefault(t), holders.GetValueOrDefault(t)), StringComparer.Ordinal);
    }

    /// <summary>A key's type as Postgres prints it (format_type), which a generation records: an alias spelled by the app is the same type.</summary>
    private static string? Canonical(string? storeType) =>
        storeType is null ? null : Aliases.Aggregate(storeType.Trim().ToLowerInvariant(), (type, alias) =>
            type == alias.Alias || type.StartsWith(alias.Alias + "(", StringComparison.Ordinal) ? alias.Name + type[alias.Alias.Length..] : type);

    private static readonly (string Alias, string Name)[] Aliases =
        [("int2", "smallint"), ("int4", "integer"), ("int", "integer"), ("int8", "bigint"), ("varchar", "character varying"), ("char", "character"), ("bpchar", "character")];

    /// <summary>A field's type as a generation records it (Postgres's category): text, or a whole number read as its digits.</summary>
    private static string Category(string? storeType) =>
        storeType is null ? "" : Searches.IsWholeNumber(storeType) ? "N" : "S";
}
