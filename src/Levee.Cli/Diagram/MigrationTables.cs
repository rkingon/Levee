using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Text.RegularExpressions;
using static Levee.Cli.Il;

namespace Levee.Cli;

/// <summary>
/// The tables an assembly's migrations make and the isolation they install, read from each migration's <c>Up</c> as
/// compiled, in order per context, nothing of it run. A fact is known only where a call the reader recognises proves it on
/// every run of <c>Up</c>; raw SQL, an app's own helper, a branch, or a name computed at run time leaves what it could
/// change unknown, and a policy installed after that is only declared, since what came before may have left another.
/// </summary>
internal static partial class MigrationTables
{
    private const string Levee = "Levee.EntityFrameworkCore";
    private const string InstallersType = "Levee.EntityFrameworkCore.LeveeMigrationBuilderExtensions";
    private const string Builder = "Microsoft.EntityFrameworkCore.Migrations.MigrationBuilder";
    private const string Relational = "Microsoft.EntityFrameworkCore.Relational";
    private const string ScopeAnnotation = "Levee:ScopeIsolation";

    // EF's operations that leave every fact read here as it was.
    private static readonly HashSet<string> Neutral = new(StringComparer.Ordinal)
    {
        "AddColumn", "CreateIndex", "DropIndex", "RenameIndex", "AddPrimaryKey", "AddUniqueConstraint", "AddCheckConstraint", "InsertData",
        "UpdateData", "DeleteData", "EnsureSchema", "AlterDatabase", "CreateSequence", "AlterSequence", "DropSequence", "RenameSequence", "RestartSequence",
    };

    // EF's operations on one table that can undo what was installed on it (its scope's column, its child's key): the
    // table is their second argument; the schema's place varies.
    private static readonly HashSet<string> OnATable = new(StringComparer.Ordinal)
    {
        "DropColumn", "RenameColumn", "AlterColumn", "DropForeignKey", "AddForeignKey", "DropPrimaryKey", "DropUniqueConstraint", "DropCheckConstraint",
    };

    // Levee's that install nothing read here.
    private static readonly HashSet<string> LeveeNeutral = new(StringComparer.Ordinal) { "AddLeveeSchema", "UpgradeLeveeSchema", "HoldAggregates" };

    private sealed class Table(string name, string migration)
    {
        public string Name { get; set; } = name;
        public string Migration { get; set; } = migration;
        public Evidence<IsolationView> Isolation { get; set; } = Evidence.Unknown<IsolationView>("none of its migrations installs Levee's isolation on it");
        public IsolationView? Declared { get; set; }
        public Evidence<ChildView?> Child { get; set; } = Evidence.Of<ChildView?>(null, "none of its migrations holds it to a root");
        public Evidence<ParentsView?> Parents { get; set; } = Evidence.Of<ParentsView?>(null, "none of its migrations names partitions' parents in it");
        public Evidence<bool> Feed { get; set; } = Evidence.Of(false, "none of its migrations enables its feed");
        public Evidence<bool> AppendOnly { get; set; } = Evidence.Of(false, "none of its migrations makes it append-only");

        /// <summary>Whether it's still there isn't proved: something unread since it was made may have dropped or renamed it.</summary>
        public bool Unlisted { get; set; }

        /// <summary>Why a policy installed on it now proves nothing alone: what came before may have left another.</summary>
        public string? Taint { get; set; }

        public void Unknown(string why)
        {
            Isolation = Isolation.Known ? Evidence.Unknown<IsolationView>(why) : Isolation;
            Child = Evidence.Unknown<ChildView?>(why);
            Parents = Evidence.Unknown<ParentsView?>(why);
            Feed = Evidence.Unknown<bool>(why);
            AppendOnly = Evidence.Unknown<bool>(why);
            Taint = why;
        }
    }

    private sealed class Context(string name)
    {
        public string Name { get; } = name;
        public Dictionary<string, Table> Tables { get; } = new(StringComparer.Ordinal);

        /// <summary>Why a table first seen now may carry what an unread effect installed.</summary>
        public string? Opaque { get; set; }

        /// <param name="branched">Why the call isn't proved to run, where it's under a branch: then it proves no table there.</param>
        public Table Seen(string name, string migration, string? branched = null)
        {
            if (!Tables.TryGetValue(name, out var table))
            {
                table = Tables[name] = new Table(name, migration);
                // Made somewhere its migrations don't show: by SQL the reader can't read, another context, Levee itself.
                table.Unknown(Opaque ?? $"made where its migrations don't show, first named in {migration}");
                if (branched is not null)
                {
                    table.Unlisted = true;
                    Unproved ??= branched;
                }
            }
            table.Migration = migration;
            // A call read that acts on it fails its migration where it isn't there: it's there again, whatever ran unread before.
            table.Unlisted &= branched is not null;
            return table;
        }

        /// <summary>Why which tables it has isn't proved (raw SQL, a helper, a branch, a name at run time): its first reason.</summary>
        public string? Unproved { get; private set; }

        /// <summary>
        /// Something may have made, dropped or renamed a table unseen: no count of its tables is proved, and none it has now is
        /// proved still there. One made after this, by a call read, is.
        /// </summary>
        public void Unlist(string why)
        {
            Unproved ??= why;
            All(why);
            foreach (var table in Tables.Values)
            {
                table.Unlisted = true;
            }
        }

        public void All(string why)
        {
            foreach (var table in Tables.Values)
            {
                table.Unknown(why);
            }
            Opaque = why;
        }
    }

    private sealed record Migration(string Id, string Context, TypeDefinitionHandle Type);

    /// <param name="graph">The assemblies the one at <paramref name="path"/> is read with: its Levee.EntityFrameworkCore names the installers' parameters.</param>
    public static Tables Read(string path, IReadOnlyList<string> graph) => Read(path, Installers.From(graph));

    internal static Tables Read(string path, Installers installers)
    {
        using var file = File.OpenRead(path);
        using var image = new PEReader(file);
        if (!image.HasMetadata)
        {
            return new([], []);
        }
        var metadata = image.GetMetadataReader();
        if (!metadata.IsAssembly)
        {
            return new([], []);
        }
        var assembly = metadata.GetString(metadata.GetAssemblyDefinition().Name);
        var migrations = new List<Migration>();
        foreach (var handle in metadata.TypeDefinitions)
        {
            string? id = null, context = null;
            foreach (var attribute in metadata.GetTypeDefinition(handle).GetCustomAttributes().Select(metadata.GetCustomAttribute))
            {
                var type = attribute.Constructor.Kind switch
                {
                    HandleKind.MemberReference => Names.Of(metadata, metadata.GetMemberReference((MemberReferenceHandle)attribute.Constructor).Parent),
                    HandleKind.MethodDefinition => Names.Of(metadata, (MethodDefinitionHandle)attribute.Constructor),
                    _ => "",
                };
                if (type is not ("Microsoft.EntityFrameworkCore.Migrations.MigrationAttribute" or "Microsoft.EntityFrameworkCore.Infrastructure.DbContextAttribute"))
                {
                    continue;
                }
                var value = attribute.DecodeValue(Names.Instance);
                if (value.FixedArguments is [{ Value: string argument }])
                {
                    if (type.EndsWith("MigrationAttribute", StringComparison.Ordinal))
                    {
                        id = argument;
                    }
                    else
                    {
                        context = argument;
                    }
                }
            }
            if (id is not null)
            {
                migrations.Add(new(id, context ?? "", handle));
            }
        }
        var tables = new List<TableNode>();
        var inventories = new List<TableInventory>();
        foreach (var chain in migrations.GroupBy(m => m.Context, StringComparer.Ordinal))
        {
            var read = chain.OrderBy(m => m.Id, StringComparer.Ordinal).Select(m => (Migration: m, Body: Up(image, metadata, m))).ToList();
            // Decided before any table is made or dropped: a call through a copy of the builder (or on one written over it) may
            // make, drop or rename any table, and the reader follows no copy, so no list of the context's tables is proved.
            if (read.FirstOrDefault(r => r.Body is { Escapes: true }) is { Body: not null } escaped)
            {
                inventories.Add(new(chain.Key, assembly, Evidence.Unknown<int>(
                    $"{escaped.Migration.Id} keeps its MigrationBuilder in a local, a field or another slot, or writes over it, and the reader follows no copy of it")));
                continue;
            }
            var context = new Context(chain.Key);
            foreach (var (migration, body) in read)
            {
                if (body is not null)
                {
                    Apply(image, metadata, migration, body, context, installers);
                }
            }
            // A table something unread may have dropped since it was made isn't listed, as if it were still there; where any such
            // thing ran, how many tables the context has isn't known either.
            tables.AddRange(context.Tables.Values.Where(t => !t.Unlisted).Select(t => new TableNode(t.Name, context.Name, assembly, t.Migration, t.Isolation, t.Declared,
                t.Child, t.Parents, t.Feed, t.AppendOnly, Evidence.Unknown<IReadOnlyList<string>>("what writes a table isn't published: handlers write through the unit of work"))));
            inventories.Add(new(chain.Key, assembly, context.Unproved is { } unproved ? Evidence.Unknown<int>(unproved)
                : Evidence.Of(context.Tables.Count, "every migration of it read, every table it makes, drops or renames proved")));
        }
        return new([.. tables.OrderBy(t => t.Context, StringComparer.Ordinal).ThenBy(t => t.Name, StringComparer.Ordinal)],
            [.. inventories.OrderBy(i => i.Context, StringComparer.Ordinal)]);
    }

    /// <summary>What an assembly's migrations make: the tables proved, and each context's count of them, unknown where none is proved.</summary>
    internal sealed record Tables(IReadOnlyList<TableNode> Nodes, IReadOnlyList<TableInventory> Inventories);

    /// <summary>A migration's <c>Up(MigrationBuilder)</c> as compiled; null where it has none.</summary>
    private static Body? Up(PEReader image, MetadataReader metadata, Migration migration)
    {
        var type = metadata.GetTypeDefinition(migration.Type);
        var up = type.GetMethods().FirstOrDefault(m => metadata.GetString(metadata.GetMethodDefinition(m).Name) == "Up"
            && metadata.GetMethodDefinition(m).DecodeSignature(Names.Instance, null).ParameterTypes is [Builder]);
        return up.IsNil ? null : Il.Read(image, metadata, up);
    }

    private static void Apply(PEReader image, MetadataReader metadata, Migration migration, Body body, Context context, Installers installers)
    {
        var type = metadata.GetTypeDefinition(migration.Type);
        var id = migration.Id;
        var branched = body.Linear ? null : $"{id}'s Up branches, so what it installs isn't proved to run";
        foreach (var call in body.Calls)
        {
            var callee = call.Callee;
            var args = call.Arguments;
            if (callee.Assembly == Levee && callee.Type == InstallersType)
            {
                Install(call, context, id, branched, image, metadata, type, installers);
                continue;
            }
            if (callee.Assembly == Relational && callee.Type == Builder && callee.Instance && args.Length > 0 && args[0].Is(Kind.Parameter))
            {
                Operation(callee.Name, args, context, id, branched);
                continue;
            }
            // The builder handed to anything else (an app's own helper): it may install or undo anything.
            if (args.Any(a => a.Is(Kind.Parameter)))
            {
                context.Unlist($"{id} hands its MigrationBuilder to {callee.Type}.{callee.Name}, which the reader doesn't read");
            }
        }
    }

    private static void Operation(string name, System.Collections.Immutable.ImmutableArray<Value> args, Context context, string id, string? branched)
    {
        string? Qualified(int nameAt, int schemaAt) =>
            args.ElementAtOrDefault(nameAt).Literal is not { } table ? null
            : schemaAt < args.Length && args[schemaAt].Literal is { } schema ? $"{schema}.{table}"
            : schemaAt >= args.Length || args[schemaAt].Is(Kind.Null) ? table
            : null;

        switch (name)
        {
            case "CreateTable":
                Created(Qualified(1, 3), context, id, branched, anew: true);
                return;
            case "DropTable":
                if (Qualified(1, 2) is not { } dropped)
                {
                    context.Unlist($"{id} drops a table it names at run time");
                }
                else if (branched is not null)
                {
                    context.Unlist(branched);
                }
                else
                {
                    context.Tables.Remove(dropped);
                }
                return;
            case "RenameTable":
                var from = Qualified(1, 2);
                var to = args.ElementAtOrDefault(3).Literal is { } renamed
                    ? args.ElementAtOrDefault(4).Literal is { } into ? $"{into}.{renamed}" : renamed
                    : null;
                if (from is null || to is null || branched is not null)
                {
                    context.Unlist(branched ?? $"{id} renames a table it names at run time");
                    return;
                }
                if (context.Tables.Remove(from, out var moved))
                {
                    moved.Name = to;
                    moved.Migration = id;
                    context.Tables[to] = moved;
                }
                return;
            case "Sql" when args.ElementAtOrDefault(1).Is(Kind.CredentialLeadsSql):
                return;
            case "Sql":
                if (args.ElementAtOrDefault(1).Literal is { } sql && CreatedBySql(sql) is { } made)
                {
                    Created(made, context, id, branched, anew: false, IfNotExists().IsMatch(sql));
                }
                else
                {
                    context.Unlist($"raw SQL in {id}, which the reader doesn't read");
                }
                return;
            case var neutral when Neutral.Contains(neutral):
                return;
            case var onATable when OnATable.Contains(onATable):
                var why = $"{id}'s {onATable} may undo what was installed on it";
                // Its table, by name; where its schema is passed varies by operation, so a table of that name in any schema.
                if (args.ElementAtOrDefault(2).Literal is { } table)
                {
                    var named = context.Tables.Values.Where(t => t.Name == table || t.Name.EndsWith("." + table, StringComparison.Ordinal)).ToList();
                    foreach (var each in named.Count > 0 ? named : [context.Seen(table, id, branched)])
                    {
                        each.Migration = id;
                        each.Unknown(why);
                    }
                }
                else
                {
                    context.All(why);
                }
                return;
            default:
                context.Unlist($"{id}'s {name}, which the reader doesn't read");
                return;
        }
    }

    /// <param name="anew">
    /// EF's <c>CreateTable</c>, which fails where a table of its name is there: made after something unread may have dropped
    /// it, it's there now, new. SQL's name isn't folded as Postgres folds it, so it proves no table it names is the one before.
    /// </param>
    /// <param name="ifNotExists">It may leave a table something unread made, with whatever that installed on it.</param>
    private static void Created(string? name, Context context, string id, string? branched, bool anew, bool ifNotExists = false)
    {
        if (name is null)
        {
            context.Unlist($"{id} makes a table it names at run time");
            return;
        }
        if (branched is not null || context.Tables.TryGetValue(name, out var made) && (!made.Unlisted || !anew))
        {
            context.Unlist(branched ?? $"{id} makes {name} again without dropping it");
            return;
        }
        // What something unread made of that name (a view, a table with its policies) is left as it was, and isn't proved a table.
        if (ifNotExists && context.Opaque is { } opaque)
        {
            context.Seen(name, id, opaque);
            return;
        }
        context.Tables[name] = new Table(name, id);
    }

    private static void Install(Call call, Context context, string id, string? branched, PEReader image, MetadataReader metadata, TypeDefinition migration,
        Installers installers)
    {
        var callee = call.Callee;
        var args = call.Arguments;
        if (args.Length == 0 || !args[0].Is(Kind.Parameter) || LeveeNeutral.Contains(callee.Name))
        {
            return;
        }
        // Read by the names the app's own Levee gives them: a release may add, drop or reorder a string.
        if (installers.Parameters(callee.Name, callee.ParameterTypes.Length) is not { } names)
        {
            context.All($"{id}'s {callee.Name}, as the Levee.EntityFrameworkCore its build references declares it, which the reader can't read");
            return;
        }
        bool Has(string name) => names.Contains(name, StringComparer.Ordinal);
        string? Arg(string name) => Array.IndexOf(names, name) is var i and >= 0 && i < args.Length ? args[i].Literal : null;
        var source = $"{callee.Name} in {id}";
        switch (callee.Name)
        {
            case "EnableScopeIsolation" or "EnableScopePartitionIsolation" or "EnableScopePartitionReadOnly" or "EnableScopeParentIsolation" or "EnableScopeParentWrites"
                when Has("table") && Has("column"):
                var kind = callee.Name switch
                {
                    "EnableScopeIsolation" => "scope",
                    "EnableScopePartitionIsolation" => "partition",
                    "EnableScopePartitionReadOnly" => "partition-read-only",
                    "EnableScopeParentWrites" => "parent-writes",
                    _ => "parent",
                };
                Isolate(Arg("table"), Arg("column") is { } column ? new IsolationView(kind, column) : null, context, id, branched, source);
                return;
            case "ShareAcrossScopes" or "EnablePlatformOnly" when Has("table"):
                Isolate(Arg("table"), new IsolationView(callee.Name == "ShareAcrossScopes" ? "shared" : "platform", null), context, id, branched, source);
                return;
            case "HoldChildToRoot" when Has("table") && Has("key") && Has("root") && Has("rootKey") && Has("column"):
                Fact(Arg("table"), context, id, branched, t => t.Child = branched is null && Arg("key") is { } key && Arg("root") is { } root && Arg("rootKey") is { } rootKey
                    && Arg("column") is { } column
                        ? Evidence.Of<ChildView?>(new(root, key, rootKey, column), source)
                        : Evidence.Unknown<ChildView?>(branched ?? $"{id} holds it to a root it names at run time"), all => all.Child = Evidence.Unknown<ChildView?>(all.Taint!));
                return;
            case "EnableScopeParents" when Has("table") && Has("partitionColumn") && Has("parentColumn"):
                Fact(Arg("table"), context, id, branched, t => t.Parents = branched is null && Arg("partitionColumn") is { } partition && Arg("parentColumn") is { } parent
                    ? Evidence.Of<ParentsView?>(new(partition, parent), source)
                    : Evidence.Unknown<ParentsView?>(branched ?? $"{id} names its columns at run time"), all => all.Parents = Evidence.Unknown<ParentsView?>(all.Taint!));
                return;
            // Narrows the table's scope by holder; the isolation it's drawn with is its scope's.
            case "EnableScopeHolderIsolation" when Has("table") && Has("column"):
                Fact(Arg("table"), context, id, branched, _ => { }, _ => { });
                return;
            case "EnableFeed" when Has("table"):
                Fact(Arg("table"), context, id, branched, t => t.Feed = branched is null ? Evidence.Of(true, source) : Evidence.Unknown<bool>(branched),
                    all => all.Feed = Evidence.Unknown<bool>(all.Taint!));
                return;
            case "MakeAppendOnly" when Has("table"):
                Fact(Arg("table"), context, id, branched, t => t.AppendOnly = branched is null ? Evidence.Of(true, source) : Evidence.Unknown<bool>(branched),
                    all => all.AppendOnly = Evidence.Unknown<bool>(all.Taint!));
                return;
            case "EnableDeclaredIsolation" when Has("targetModel"):
                if (Array.IndexOf(names, "targetModel") is not (var at and >= 0) || at >= args.Length || !args[at].Is(Kind.TargetModel) || branched is not null)
                {
                    context.All(branched ?? $"{id} installs what a model it builds at run time declares");
                    return;
                }
                Declared(TargetModel(image, metadata, migration), context, id);
                return;
            default:
                context.All($"{id}'s {callee.Name}, which this version of the reader doesn't read");
                return;
        }
    }

    /// <summary>
    /// Levee's installers as the Levee.EntityFrameworkCore the app's build references declares them: each one's parameters
    /// by name, the builder first, by its name and its number of them.
    /// </summary>
    internal sealed class Installers
    {
        private readonly Dictionary<(string, int), string[]> _parameters = [];

        public static readonly Installers None = new();

        public static Installers From(IEnumerable<string> graph)
        {
            var installers = new Installers();
            if (graph.FirstOrDefault(p => Path.GetFileNameWithoutExtension(p) == Levee) is not { } path || !File.Exists(path))
            {
                return installers;
            }
            using var file = File.OpenRead(path);
            using var image = new PEReader(file);
            var metadata = image.GetMetadataReader();
            foreach (var type in metadata.TypeDefinitions.Select(metadata.GetTypeDefinition).Where(t => metadata.GetString(t.Namespace) == Levee
                && metadata.GetString(t.Name) == "LeveeMigrationBuilderExtensions"))
            {
                foreach (var method in type.GetMethods().Select(metadata.GetMethodDefinition))
                {
                    var count = method.DecodeSignature(Names.Instance, null).ParameterTypes.Length;
                    var names = new string[count];
                    foreach (var parameter in method.GetParameters().Select(metadata.GetParameter).Where(p => p.SequenceNumber > 0 && p.SequenceNumber <= count))
                    {
                        names[parameter.SequenceNumber - 1] = metadata.GetString(parameter.Name);
                    }
                    installers._parameters[(metadata.GetString(method.Name), count)] = names;
                }
            }
            return installers;
        }

        public string[]? Parameters(string name, int count) => _parameters.GetValueOrDefault((name, count));
    }

    /// <summary>A fact of one table: of every table, unknown, where the table is named at run time.</summary>
    private static void Fact(string? table, Context context, string id, string? branched, Action<Table> set, Action<Table> unknown)
    {
        if (table is null)
        {
            foreach (var each in context.Tables.Values)
            {
                each.Taint ??= $"{id} names a table at run time";
                unknown(each);
            }
            context.Opaque ??= $"{id} names a table at run time";
            return;
        }
        set(context.Seen(table, id, branched));
    }

    private static void Isolate(string? table, IsolationView? view, Context context, string id, string? branched, string source)
    {
        if (table is null)
        {
            context.All($"{id} installs isolation on a table it names at run time");
            return;
        }
        var seen = context.Seen(table, id, branched);
        if (view is null || branched is not null)
        {
            seen.Isolation = Evidence.Unknown<IsolationView>(branched ?? $"{id} installs it with a column named at run time");
            seen.Declared = view;
            seen.Taint ??= seen.Isolation.Source;
            return;
        }
        if (seen.Taint is { } taint)
        {
            // Levee's installer adds its policy beside any other: what an unread effect left may still be there.
            seen.Isolation = Evidence.Unknown<IsolationView>($"{source}, after {taint}");
            seen.Declared = view;
            return;
        }
        seen.Isolation = Evidence.Of(view, source);
        seen.Declared = null;
    }

    /// <summary>
    /// <c>EnableDeclaredIsolation(TargetModel)</c>: each entity its migration's target model declares one scope's, on its
    /// table's column. It replaces any policy the table had, so what it installs is proved whatever came before.
    /// </summary>
    private static void Declared(Declarations declarations, Context context, string id)
    {
        if (declarations.Unplaced is { } unplaced)
        {
            context.All($"{unplaced} in {id}'s target model");
        }
        foreach (var (table, column) in declarations.Scoped)
        {
            var seen = context.Seen(table, id);
            if (column is null)
            {
                seen.Isolation = Evidence.Unknown<IsolationView>($"{id}'s target model maps its scope's column in a way the reader can't place");
                seen.Declared = new("scope", null);
                seen.Taint ??= seen.Isolation.Source;
                continue;
            }
            seen.Isolation = Evidence.Of(new IsolationView("scope", column), $"HasScopeIsolation, installed by EnableDeclaredIsolation in {id}");
            seen.Declared = null;
            seen.Taint = null;
        }
    }

    /// <param name="Scoped">Each declared table and its scope's column; a null column where it can't be placed.</param>
    /// <param name="Unplaced">Why a declaration's table can't be named, so every table's isolation may have changed.</param>
    private sealed record Declarations(IReadOnlyList<(string Table, string? Column)> Scoped, string? Unplaced);

    private sealed class Entity
    {
        public List<string?> Tables { get; } = [];
        public List<string?> Scopes { get; } = [];
        public Dictionary<string, List<string?>> Columns { get; } = new(StringComparer.Ordinal);
        public bool Unread { get; set; }
    }

    /// <summary>
    /// What the migration's target model (its <c>BuildTargetModel</c>) declares one scope's: every <c>Entity("Ns.Type", b =&gt; ...)</c>
    /// callback read, combined per entity, as the model EF builds combines them.
    /// </summary>
    private static Declarations TargetModel(PEReader image, MetadataReader metadata, TypeDefinition migration)
    {
        var build = migration.GetMethods().FirstOrDefault(m => metadata.GetString(metadata.GetMethodDefinition(m).Name) == "BuildTargetModel");
        if (build.IsNil)
        {
            return new([], "no BuildTargetModel (no Designer)");
        }
        var body = Il.Read(image, metadata, build);
        if (!body.Linear)
        {
            return new([], "BuildTargetModel branches");
        }
        var entities = new SortedDictionary<string, Entity>(StringComparer.Ordinal);
        var read = new HashSet<int>();
        foreach (var call in body.Calls)
        {
            if (call.Callee.Name == "Entity" && call.Arguments is [{ Kind: Kind.Parameter }, { Kind: Kind.String } name, { Kind: Kind.Method } lambda])
            {
                var entity = entities.TryGetValue(name.Text!, out var found) ? found : entities[name.Text!] = new Entity();
                read.Add(lambda.Token);
                Callback(image, metadata, lambda.Token, entity);
            }
            else if (call.Arguments.Any(a => a.Is(Kind.Parameter)) && !call.Callee.Assembly.StartsWith("Microsoft.EntityFrameworkCore", StringComparison.Ordinal)
                && !call.Callee.Assembly.StartsWith("Npgsql.EntityFrameworkCore", StringComparison.Ordinal))
            {
                return new([], $"BuildTargetModel hands its ModelBuilder to {call.Callee.Type}.{call.Callee.Name}");
            }
        }
        // A declaration in a callback no Entity(...) call above hands on (an owned type's, a nested one's) can't be placed.
        if (Declares(image, metadata, migration, read))
        {
            return new([], "a declaration the reader can't place");
        }
        var scoped = new List<(string, string?)>();
        foreach (var (name, entity) in entities)
        {
            if (entity.Scopes.Count == 0)
            {
                continue;
            }
            var table = entity.Tables.Distinct().ToList() is [{ } only] ? only : null;
            if (table is null)
            {
                return new([], $"{name}'s table");
            }
            var property = entity.Scopes.Distinct().ToList() is [{ } one] ? one : null;
            var column = entity.Unread || property is null ? null
                : !entity.Columns.TryGetValue(property, out var named) ? property
                : named.Distinct().ToList() is [{ } renamed] ? renamed
                : null;
            scoped.Add((table, column));
        }
        return new(scoped, null);
    }

    private static void Callback(PEReader image, MetadataReader metadata, int token, Entity entity)
    {
        var handle = System.Reflection.Metadata.Ecma335.MetadataTokens.EntityHandle(token);
        if (handle.Kind != HandleKind.MethodDefinition)
        {
            entity.Unread = true;
            return;
        }
        var body = Il.Read(image, metadata, (MethodDefinitionHandle)handle);
        entity.Unread |= !body.Linear;
        foreach (var call in body.Calls)
        {
            var args = call.Arguments;
            switch (call.Callee.Name)
            {
                case "ToTable" when args.Length >= 2 && args[0].Is(Kind.Parameter):
                    var schema = args.Length >= 3 ? args[2] : new Value(Kind.Null);
                    entity.Tables.Add(args[1].Literal is { } table && (schema.Is(Kind.Null) || schema.Is(Kind.String))
                        ? schema.Literal is { } s ? $"{s}.{table}" : table
                        : null);
                    break;
                case "HasAnnotation" when args.Length >= 3 && args[0].Is(Kind.Parameter) && (args[1].Literal == ScopeAnnotation || args[1].Is(Kind.Opaque) || args[1].Is(Kind.CredentialLeadsSql)):
                    entity.Scopes.Add(args[1].Literal == ScopeAnnotation ? args[2].Literal : null);
                    break;
                case "HasBaseType" when args.Length >= 1 && args[0].Is(Kind.Parameter):
                    entity.Unread = true;
                    break;
                case "HasColumnName" when args.Length >= 2 && args[0].Is(Kind.Property):
                    (entity.Columns.TryGetValue(args[0].Text!, out var names) ? names : entity.Columns[args[0].Text!] = []).Add(args[1].Literal);
                    break;
                default:
                    if (args.Any(a => a.Is(Kind.Parameter)) && !call.Callee.Assembly.StartsWith("Microsoft.EntityFrameworkCore", StringComparison.Ordinal)
                        && !call.Callee.Assembly.StartsWith("Npgsql.EntityFrameworkCore", StringComparison.Ordinal))
                    {
                        entity.Unread = true;
                    }
                    break;
            }
        }
    }

    /// <summary>Whether a callback of the target model's that wasn't read as an entity's names Levee's scope annotation.</summary>
    private static bool Declares(PEReader image, MetadataReader metadata, TypeDefinition migration, HashSet<int> read)
    {
        foreach (var nested in migration.GetNestedTypes().Select(metadata.GetTypeDefinition))
        {
            foreach (var method in nested.GetMethods())
            {
                var token = System.Reflection.Metadata.Ecma335.MetadataTokens.GetToken(method);
                if (read.Contains(token) || !metadata.GetString(metadata.GetMethodDefinition(method).Name).Contains("<BuildTargetModel>", StringComparison.Ordinal))
                {
                    continue;
                }
                if (Il.Read(image, metadata, method).Calls.Any(c => c.Callee.Name == "HasAnnotation" && c.Arguments.Length >= 2
                    && (c.Arguments[1].Literal == ScopeAnnotation || c.Arguments[1].Is(Kind.Opaque) || c.Arguments[1].Is(Kind.CredentialLeadsSql))))
                {
                    return true;
                }
            }
        }
        return false;
    }

    /// <summary>
    /// The table one statement of SQL makes, where it's no more than that: <c>create table [if not exists] name ( ... )</c>,
    /// its parentheses balanced, nothing after them, and no query in it. Anything else is SQL the reader doesn't read.
    /// </summary>
    internal static string? CreatedBySql(string sql)
    {
        var text = sql.Trim();
        if (text.EndsWith(';'))
        {
            text = text[..^1].TrimEnd();
        }
        if (text.Contains(';', StringComparison.Ordinal) || text.Contains('$', StringComparison.Ordinal) || SelectWord().IsMatch(text)
            || CreateTable().Match(text) is not { Success: true } head)
        {
            return null;
        }
        var depth = 0;
        for (var i = head.Length - 1; i < text.Length; i++)
        {
            depth += text[i] switch { '(' => 1, ')' => -1, _ => 0 };
            if (depth == 0)
            {
                return i == text.Length - 1 ? string.Join('.', Identifier().Matches(head.Groups["name"].Value).Select(Folded)) : null;
            }
        }
        return null;
    }

    [GeneratedRegex(@"\A(?i:create\s+table\s+(?:if\s+not\s+exists\s+)?)(?<name>(?:""[^""]+""|[A-Za-z_][A-Za-z0-9_]*)(?:\.(?:""[^""]+""|[A-Za-z_][A-Za-z0-9_]*))?)\s*\(")]
    private static partial Regex CreateTable();

    [GeneratedRegex(@"\b(?i:select|as)\b")]
    private static partial Regex SelectWord();

    [GeneratedRegex(@"\A\s*(?i:create\s+table\s+if\s+not\s+exists)\b")]
    private static partial Regex IfNotExists();

    [GeneratedRegex(@"""[^""]+""|[A-Za-z_][A-Za-z0-9_]*")]
    private static partial Regex Identifier();

    // As Postgres reads a name: one unquoted folded to lower case, one quoted as written.
    private static string Folded(Match part) => part.Value.StartsWith('"') ? part.Value[1..^1] : part.Value.ToLowerInvariant();
}
