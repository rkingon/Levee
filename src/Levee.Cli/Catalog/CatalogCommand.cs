using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Levee.Cli;

/// <summary>
/// <c>dotnet levee catalog</c>: the operations a Host serves, read from its build's metadata. Nothing of the app runs: the
/// attributes the generator reads, and those it writes, from every roled assembly the Host references.
/// </summary>
[Brief("Seeing what the platform serves (every operation, its input, result and errors)",
    Shape = "Builds the Host and lists every operation it serves; `--json` prints it as it's published.",
    Doc = "docs/clients.md#What's in it")]
internal static partial class CatalogCommand
{
    public const string Command = "catalog";

    public static async Task RunAsync(Args args, string workingDirectory, TextWriter output, CancellationToken ct)
    {
        var (target, project, solution) = await TargetAsync(args, workingDirectory, ct);
        var catalog = project is null ? Read(target) : await TestedAsync(project, target, args.Flag("no-build"), ct, solution: solution);
        if (args.Flag("write"))
        {
            var path = CatalogFile.Beside(project ?? throw new CliException(
                "--write puts catalog.json beside the project it's the catalog of. Fix: name the project (its .csproj), or run it inside the app for its one Host."));
            // What the write records is said as it's written, so a change that strands a client or a queued job is seen
            // even by whoever never ran diff first.
            var recorded = File.Exists(path) ? CatalogDiff.Of(await File.ReadAllTextAsync(path, ct), path, catalog) : [];
            CatalogFile.Write(path, catalog);
            await output.WriteLineAsync($"  write  {path}");
            if (recorded.Where(c => c.Untested).ToList() is { Count: > 0 } untested)
            {
                await output.WriteLineAsync($"It records {(untested.Count == 1 ? "an outcome" : $"{untested.Count} outcomes")} a test asserted and none does now: what each held is held by nothing.");
                foreach (var change in untested)
                {
                    await output.WriteLineAsync($"  {Diff.Line(change)}");
                }
            }
            if (recorded.Where(c => c.Breaking).ToList() is { Count: > 0 } breaking)
            {
                await output.WriteLineAsync($"It records {(breaking.Count == 1 ? "a breaking change" : $"{breaking.Count} breaking changes")}: each strands a client built on the catalog it "
                    + "replaced, a job queued before this deploys, or an answer the platform kept, until the change ships.");
                foreach (var change in breaking)
                {
                    await output.WriteLineAsync($"  {Diff.Line(change)}");
                }
                await output.WriteLineAsync("If any of that is published (a client, a job in a deployed queue), keep what each change strands, as its Fix says, and "
                    + "write the catalog again; dotnet levee diff says the same before anything is written.");
            }
            return;
        }
        if (args.Flag("json"))
        {
            await output.WriteAsync(CatalogFile.Serialize(catalog));
            return;
        }
        if (catalog.Operations.Count == 0)
        {
            await output.WriteLineAsync($"No operations in {target.Target}.");
        }
        else
        {
            await TableAsync(output, ["NAME", "ACCESS", "EFFECTS", "IDEMPOTENCY", "SCOPE", "HANDLED", "EVENT", "SUMMARY"], [.. catalog.Operations.Select(o => new[]
            {
                o.Name, o.Access, CatalogNames.Of(o.Effects), CatalogNames.Of(o.Idempotency),
                CatalogNames.Of(o.Scope) + (o.Holders switch { Holders.Any => ", every holder", Holders.Consent => ", consents for a holder", _ => "" }) + (o.Internal ? ", internal" : "") + (o.Streams ? ", streams" : "")
                    + (o.Module is { } module ? $", staff ({module})" : "") + (o.Destructive ? ", approved" : "") + (o.EndsPartition ? ", ends it" : ""),
                o.Handled ? "yes" : "NO", o.Event is null ? "" : o.Event.Name ?? "none", o.Summary,
            })]);
        }
        if (catalog.Access.Count > 0)
        {
            await output.WriteLineAsync();
            await TableAsync(output, ["ACCESS", "LINE"], [.. catalog.Access.Select(a => new[] { a.Key, a.Value })]);
        }
        if (catalog.Events.Count > 0)
        {
            await output.WriteLineAsync();
            await TableAsync(output, ["EVENT", "TYPE"], [.. catalog.Events.Select(e => new[] { e.Name, e.Type })]);
        }
        if (catalog.Meters.Count > 0)
        {
            await output.WriteLineAsync();
            await TableAsync(output, ["METER", "UNIT", "RECORDED"], [.. catalog.Meters.Select(m => new[] { m.Name, m.Unit, m.Recorded ? "yes" : "no" })]);
        }
        if (catalog.Processes.Count > 0)
        {
            await output.WriteLineAsync();
            await TableAsync(output, ["PROCESS", "STEPS"], [.. catalog.Processes.Select(p => new[] { p.Name, string.Join(", ", p.Steps.Select(s => s.Name ?? $"({s.Result})")) })]);
        }
    }

    private static async Task TableAsync(TextWriter output, string[] header, List<string[]> rows)
    {
        var widths = header.Select((h, i) => rows.Select(r => r[i].Length).Append(h.Length).Max()).ToArray();
        foreach (var row in rows.Prepend(header))
        {
            await output.WriteLineAsync(string.Join("  ", row.Select((cell, i) => i == row.Length - 1 ? cell : cell.PadRight(widths[i]))).TrimEnd());
        }
    }

    /// <summary>
    /// What to read (see <see cref="Read(string, string?)"/>), and the project it's the build of when the target names one: by
    /// default the app's one Host, a .csproj, or a directory holding one project, each read as its build's assembly; else an
    /// assembly, or a build's directory.
    /// </summary>
    /// <returns>The app's solution too, when the project is its one Host, found in it.</returns>
    internal static async Task<(Build Target, string? Project, string? Solution)> TargetAsync(Args args, string workingDirectory, CancellationToken ct)
    {
        var target = args.Count > 0 ? Path.GetFullPath(args.Positional(0, "the host"), workingDirectory) : null;
        var solution = target is null ? Files.Solution(Files.AppRoot(workingDirectory)) : null;
        var project = target switch
        {
            null => Files.OneProjectOf(Path.GetDirectoryName(solution)!, "Host", "name the one to read: dotnet levee catalog <its .csproj>"),
            _ when target.EndsWith(".csproj", StringComparison.Ordinal) => target,
            _ when Directory.Exists(target) && Directory.GetFiles(target, "*.csproj") is [var only] => only,
            _ when Directory.Exists(target) && Directory.GetFiles(target, "*.csproj") is [var first, ..] =>
                throw new CliException($"{target} holds several projects. Fix: name the one to read: dotnet levee catalog {first}"),
            _ => null,
        };
        var read = project is not null ? await BuildAsync(project, args.Flag("no-build"), ct)
            : Directory.Exists(target) || File.Exists(target) ? new Build(target!, null)
            : throw new CliException($"{target} isn't a project, an assembly or a directory.");
        return (read, project, solution);
    }

    /// <summary>What to read, and where restore put its packages: a project's own folders, as its restore resolved them, when it's known.</summary>
    /// <param name="Role">The project's <c>LeveeRole</c>, when it's a project's build.</param>
    internal sealed record Build(string Target, IReadOnlyList<string>? Packages, string? Role = null);

    /// <param name="Scope">Whose rows it sees: <c>input</c>, <c>caller</c>, <c>unscoped</c> (none), <c>platform</c> (every tenant's) or <c>parent</c> (its caller's parent's own).</param>
    /// <param name="Type">Its input's type: a record in <paramref name="Types"/>.</param>
    /// <param name="Result">What it answers with, or each item a subscription streams.</param>
    /// <param name="Replayable">Whether a write retried under its key is answered what was kept: not when its result may carry a secret.</param>
    /// <param name="Errors">The codes its handler declares it fails with; Levee's own come on top of every operation's.</param>
    /// <param name="Refusals">What the access policy and admissions may refuse it with, before it runs: every operation's alike.</param>
    /// <param name="Types">Every named type its input and result reach, by name.</param>
    /// <param name="Event">What its product events are called where it isn't its name, or that it's none; null, and not written, when it's its name.</param>
    /// <param name="Versioned">Held to the version its caller saw (<c>IVersionedOperation</c>), so a stale edit is refused; written only when it is.</param>
    /// <param name="Holders">Whose held rows it reaches: <c>any</c>, every holder's in its scope; written only then, so a catalog without it reaches its own.</param>
    /// <param name="Assembly">The assembly declaring it, as the build read it; never written, so a catalog read back has none.</param>
    /// <param name="Module">The module of Levee's own contributing it, the platform's staff's alone; written only then.</param>
    /// <param name="Destructive">Run only once a person approved each call; written only when it is.</param>
    /// <param name="EndsPartition">Its write may end its partition; written only when it may.</param>
    internal sealed record OperationView(string Name, string Access, [property: JsonConverter(typeof(CatalogNames.EffectsJson))] Effects Effects,
        Idempotency Idempotency, bool Platform, OperationScope Scope, bool Internal, bool Streams,
        bool Handled, string Summary, string Type, TypeRef Result, bool Replayable, IReadOnlyList<string> Errors, IReadOnlyList<string> Refusals,
        [property: JsonPropertyOrder(1)] IReadOnlyDictionary<string, TypeShape> Types,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] OperationEvent? Event = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool Versioned = false,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] Join Joins = Join.None,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] Holders Holders = Holders.Own,
        [property: JsonIgnore] string Assembly = "",
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Module = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool Destructive = false,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool EndsPartition = false)
    {
        /// <summary>The name its product events go by downstream, or null when it's none.</summary>
        [JsonIgnore]
        public string? EventName => Event is null ? Name : Event.Name;
    }

    /// <summary>A product event the app declares (a <c>[ProductEvent]</c> record), tracked from a handler.</summary>
    /// <param name="Name">What it's called downstream: its attribute's name, or its type's.</param>
    /// <param name="Type">Its record: a type in <paramref name="Types"/>.</param>
    /// <param name="Types">Every named type it reaches, by name.</param>
    internal sealed record EventView(string Name, string Type, IReadOnlyDictionary<string, TypeShape> Types);

    /// <summary>A meter an adapter reports usage on (<c>[Meter]</c>): what a report downstream and a metric's dimension are keyed by.</summary>
    /// <param name="Name">The meter's name.</param>
    /// <param name="Unit">What its quantities count.</param>
    /// <param name="Recorded">Each report is a durable record (<c>IUsageRecords</c>); written only when it is.</param>
    internal sealed record MeterView(string Name, string Unit, [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool Recorded = false);

    /// <summary>A process's job, as what it keeps across a deploy: its input, and each step's recorded result.</summary>
    /// <param name="Name">What a queued job names it by: its input's type and assembly, as the worker resolves it.</param>
    /// <param name="Input">Its input's type, read strictly on every run: a named one is in <paramref name="Types"/>.</param>
    /// <param name="Steps">Each step its code records, by name (a template with <c>{}</c> where it's built, null where it's computed), read tolerantly.</param>
    /// <param name="Types">Every named type they reach, by name.</param>
    internal sealed record ProcessView(string Name, TypeRef Input, IReadOnlyList<StepView> Steps, IReadOnlyDictionary<string, TypeShape> Types);

    /// <param name="Name">What it's recorded under: as written, a template where it's interpolated (<c>publish:{}</c>), null where it's computed.</param>
    /// <param name="Result">What it records.</param>
    internal sealed record StepView(string? Name, TypeRef Result);

    /// <summary>What a target publishes: the operations it serves, the product events their contracts declare, what its processes keep, and what the app's tests assert of them.</summary>
    /// <param name="Tested">What the app's tests assert, read with a composition root's project; null for anything else (an assembly, a Contracts build).</param>
    [JsonConverter(typeof(CatalogJson))]
    internal sealed record CatalogView(IReadOnlyList<OperationView> Operations, IReadOnlyList<EventView> Events, TestedView? Tested = null)
    {
        public CatalogView(IReadOnlyList<OperationView> operations)
            : this(operations, [])
        {
        }

        /// <summary>What each process's job keeps; none in a catalog from before they were published.</summary>
        public IReadOnlyList<ProcessView> Processes { get; init; } = [];

        /// <summary>Each meter the adapters declare, by name; none in a catalog from before they were published.</summary>
        public IReadOnlyList<MeterView> Meters { get; init; } = [];

        /// <summary>Each described access word's line, by the word (<c>[assembly: AccessWord]</c>); none in a catalog from before they were published.</summary>
        public IReadOnlyDictionary<string, string> Access { get; init; } = new SortedDictionary<string, string>(StringComparer.Ordinal);

        /// <summary>Each status a vendor action in the build reads its answer by: what a test may answer, never written.</summary>
        [JsonIgnore]
        public IReadOnlyList<VendorMap> Maps { get; init; } = [];

        /// <summary>The adapter assemblies in the build that say nothing of their actions' statuses (built before LeveeMaps), never written.</summary>
        [JsonIgnore]
        public IReadOnlyList<string> Unmapped { get; init; } = [];
    }

    /// <summary>A status a vendor action reads its answer by.</summary>
    internal sealed record VendorMap(string Provider, string Action, int Status);

    /// <summary>
    /// What the app's tests assert of what the build declares, every test project's together: each operation a test sends
    /// through the dispatcher and each declared code it asserts on that send (by name), each status a vendor action reads
    /// answered on its wire (by provider). Only what's asserted is written, so a test deleted is a line gone from the diff.
    /// </summary>
    internal sealed record TestedView(IReadOnlyDictionary<string, OperationTested> Operations, IReadOnlyDictionary<string, IReadOnlyList<int>> Vendors);

    /// <param name="Sent">A test sends it through the dispatcher.</param>
    /// <param name="Codes">The declared codes a test asserts it fails with, on its send's result.</param>
    internal sealed record OperationTested(bool Sent, IReadOnlyList<string> Codes);

    /// <summary>A catalog with events, processes, what's tested or access words' lines, as it's written; one with none of them is the list of its operations alone.</summary>
    private sealed record WithEvents(IReadOnlyList<OperationView> Operations, IReadOnlyList<EventView> Events,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] TestedView? Tested = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<ProcessView>? Processes = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyDictionary<string, string>? Access = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<MeterView>? Meters = null);

    private sealed class CatalogJson : JsonConverter<CatalogView>
    {
        public override CatalogView Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) => reader.TokenType switch
        {
            JsonTokenType.StartArray => new(JsonSerializer.Deserialize<IReadOnlyList<OperationView>>(ref reader, options)!),
            JsonTokenType.StartObject when JsonSerializer.Deserialize<WithEvents>(ref reader, options) is { } read => new(read.Operations, read.Events, read.Tested)
            {
                Processes = read.Processes ?? [],
                Access = read.Access ?? new SortedDictionary<string, string>(StringComparer.Ordinal),
                Meters = read.Meters ?? [],
            },
            _ => throw new JsonException("A catalog is the list of its operations, or an object of its operations and its events."),
        };

        public override void Write(Utf8JsonWriter writer, CatalogView value, JsonSerializerOptions options)
        {
            if (value.Events.Count == 0 && value.Tested is null && value.Processes.Count == 0 && value.Access.Count == 0 && value.Meters.Count == 0)
            {
                JsonSerializer.Serialize(writer, value.Operations, options);
            }
            else
            {
                JsonSerializer.Serialize(writer, new WithEvents(value.Operations, value.Events, value.Tested, value.Processes.Count == 0 ? null : value.Processes,
                    value.Access.Count == 0 ? null : new SortedDictionary<string, string>(value.Access.ToDictionary(), StringComparer.Ordinal),
                    value.Meters.Count == 0 ? null : value.Meters), options);
            }
        }
    }

    internal static CatalogView Read(Build build) => Read(build.Target, build.Packages);

    /// <summary>
    /// The operations <paramref name="target"/> serves: those its composition root (a Composition project, or a Host that
    /// composes itself) says its catalog holds, found among the roled assemblies it references, transitively, which resolve
    /// their contracts. Where nothing in reach composes (a Contracts project's build), the operations those assemblies declare.
    /// Its product events are those declared beside the operations it serves; with no composition, every one in reach.
    /// An assembly (a project's build) is that assembly's references; a directory is every assembly in it, each with its own.
    /// A reference is found beside the target, else where a deps.json there says restore put it (a library's output holds
    /// its project references but not its packages, and a package may be the app's own Contracts).
    /// </summary>
    /// <param name="packages">The folders restore put packages in, the first that holds one winning, as the project's restore
    /// resolved them; when they aren't known (an assembly or a directory named alone), NuGet's global folder.</param>
    internal static CatalogView Read(string target, IReadOnlyList<string>? packages = null)
    {
        var graph = Graph(target, packages);
        using var context = new MetadataLoadContext(new PathAssemblyResolver([.. Frameworks(), .. graph]));
        try
        {
            return Read(context, [.. graph.Where(Roled)], [.. graph.Where(Moduled)]);
        }
        catch (FileNotFoundException e)
        {
            var missing = Quoted().Match(e.Message) is { Success: true } m ? new AssemblyName(m.Groups[1].Value).Name : e.FileName ?? "an assembly";
            throw new CliException($"Can't read the operations in {target}: they reference {missing}, which isn't beside them or where a deps.json there says restore put it. "
                + "Fix: point at the project or its directory (dotnet levee catalog src/App.Composition), which is built and read with everything it references.");
        }
    }

    /// <summary>
    /// The target's assemblies and every one they reference, transitively, beside them or restored: what a
    /// <see cref="MetadataLoadContext"/> reading them resolves from, with the shared frameworks.
    /// </summary>
    internal static IReadOnlyList<string> Graph(string target, IReadOnlyList<string>? packages)
    {
        var assembly = File.Exists(target);
        var directory = assembly ? Path.GetDirectoryName(Path.GetFullPath(target))! : target;
        // In order, so the first of two copies found wins the same way on every machine.
        string[] roots = assembly ? [Path.GetFullPath(target)] : [.. Directory.GetFiles(directory, "*.dll").Order(StringComparer.Ordinal)];
        var deps = assembly
            ? Path.ChangeExtension(roots[0], ".deps.json") is var own && File.Exists(own) ? [own] : []
            : Directory.GetFiles(directory, "*.deps.json").Order(StringComparer.Ordinal).ToArray();
        var folders = packages ?? [GlobalPackagesFolder()];
        var restored = new Dictionary<string, Restore>(StringComparer.OrdinalIgnoreCase);
        foreach (var asset in deps.SelectMany(d => Restored(d, folders)))
        {
            restored.TryAdd(asset.Name, asset);
        }
        return Referenced(roots, directory, restored, folders);
    }

    /// <summary>
    /// The roots and every assembly they reference, transitively, that's beside them or restored: by the references in their
    /// metadata, so nothing is loaded. What's beside wins over restore's copy; what's neither (a framework's) the resolver finds.
    /// </summary>
    /// <remarks>
    /// A reference the deps.json says restore put somewhere, and that isn't there, is named, not passed over: an app's
    /// Contracts restored as a package would otherwise be a catalog with its operations silently missing.
    /// </remarks>
    private static List<string> Referenced(IEnumerable<string> roots, string directory, Dictionary<string, Restore> restored, IReadOnlyList<string> folders)
    {
        var found = new List<string>();
        var named = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var pending = new Queue<string>(roots.Where(r => named.Add(Path.GetFileNameWithoutExtension(r))));
        while (pending.TryDequeue(out var path))
        {
            found.Add(path);
            foreach (var reference in References(path).Where(named.Add))
            {
                if (Path.Combine(directory, reference + ".dll") is var beside && File.Exists(beside))
                {
                    pending.Enqueue(beside);
                }
                else if (restored.TryGetValue(reference, out var package))
                {
                    pending.Enqueue(package.Path ?? throw new CliException(
                        $"{Path.GetFileName(path)} references {reference}, which its deps.json says restore put at {package.Asset}, and it isn't in "
                        + $"{string.Join(" or ", folders)}. Fix: restore the project (dotnet restore), or name the project so its own package folders are read."));
                }
            }
        }
        return found;
    }

    /// <summary>A package's runtime asset a deps.json names: where it was found (the first folder that holds it), or null.</summary>
    private sealed record Restore(string Name, string Asset, string? Path);

    private static IEnumerable<string> References(string path)
    {
        try
        {
            using var file = File.OpenRead(path);
            using var image = new PEReader(file);
            if (!image.HasMetadata)
            {
                return [];
            }
            var metadata = image.GetMetadataReader();
            return [.. metadata.AssemblyReferences.Select(r => metadata.GetString(metadata.GetAssemblyReference(r).Name))];
        }
        catch (BadImageFormatException)
        {
            return [];
        }
    }

    [GeneratedRegex("'([^']+)'")]
    private static partial Regex Quoted();

    private static CatalogView Read(MetadataLoadContext context, string[] roledAssemblies, string[]? moduleAssemblies = null)
    {
        var roled = roledAssemblies.Select(context.LoadFromAssemblyPath).ToList();
        var generated = roled.SelectMany(a => a.GetCustomAttributesData()).ToList();
        // A module of Levee's own declares what its package handles as the generator does an app's: its operations read as handled.
        var handled = generated.Concat((moduleAssemblies ?? []).Select(context.LoadFromAssemblyPath).SelectMany(a => a.GetCustomAttributesData()))
            .Where(d => d.AttributeType.FullName == "Levee.LeveeHandlesAttribute")
            .Select(d => Identity((Type)d.ConstructorArguments[0].Value!))
            .ToHashSet(StringComparer.Ordinal);
        // The same set the generated composition hands the catalog: every roled assembly's.
        List<string> refusals = [.. generated
            .Where(d => d.AttributeType.FullName == "Levee.LeveeRefusesAttribute")
            .Select(d => (string)d.ConstructorArguments[0].Value!)
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)];
        var contracts = generated
            .Where(d => d.AttributeType.FullName == "Levee.LeveeContractAttribute")
            .GroupBy(d => Identity((Type)d.ConstructorArguments[0].Value!), StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Count() == 1
                ? (string)g.Single().ConstructorArguments[1].Value!
                : throw new CliException($"{g.Key} has {g.Count()} contracts in its build, where the generator writes one: one is written by hand (LEVEE020)."), StringComparer.Ordinal);

        // A composition root's catalog is what it serves; with none in reach, what the assemblies declare.
        var serves = generated.Where(d => d.AttributeType.FullName == "Levee.LeveeServesAttribute").ToList();
        IEnumerable<Type> operations = serves.Count > 0
            ? serves.SelectMany(d => (IReadOnlyCollection<CustomAttributeTypedArgument>)d.ConstructorArguments[0].Value!).Select(a => (Type)a.Value!)
                .DistinctBy(Identity, StringComparer.Ordinal)
            : roled.SelectMany(Types);
        List<(Type Type, CustomAttributeData Attribute)> served = [.. operations
            .Select(t => (Type: t, Attribute: t.GetCustomAttributesData().FirstOrDefault(d => d.AttributeType.FullName == "Levee.OperationAttribute")))
            .Where(x => x.Attribute is not null)
            .Select(x => (x.Type, x.Attribute!))];
        List<OperationView> views = [.. served
            .Select(x => View(x.Type, x.Attribute, handled.Contains(Identity(x.Type)), refusals, Contract(x.Type, contracts.GetValueOrDefault(Identity(x.Type)))))
            .OrderBy(o => o.Name, StringComparer.Ordinal)];

        // The events of the contracts it serves: a Contracts project it only calls (another platform's SDK) isn't its own.
        var owners = serves.Count > 0 ? served.Select(x => x.Type.Assembly.FullName).ToHashSet(StringComparer.Ordinal) : null;
        var events = generated
            .Where(d => d.AttributeType.FullName == "Levee.LeveeEventAttribute")
            .Select(d => (Type: (Type)d.ConstructorArguments[0].Value!, Written: (string)d.ConstructorArguments[1].Value!))
            .Where(e => owners is null || owners.Contains(e.Type.Assembly.FullName))
            .GroupBy(e => e.Type.FullName!, StringComparer.Ordinal)
            .Select(g => g.Count() == 1
                ? Event(g.Single().Type, g.Single().Written)
                : throw new CliException($"{g.Key} has {g.Count()} event shapes in its build, where the generator writes one: one is written by hand (LEVEE020)."))
            // By name, then type: the catalog, and a refusal naming two events, read the same whatever order the files are found in.
            .OrderBy(e => e.Name, StringComparer.Ordinal)
            .ThenBy(e => e.Type, StringComparer.Ordinal)
            .ToList();
        if (events.GroupBy(e => e.Name, StringComparer.Ordinal).FirstOrDefault(g => g.Count() > 1) is { } named)
        {
            throw new CliException($"{string.Join(" and ", named.Select(e => e.Type))} are each the product event {named.Key}, so downstream can't tell them apart. "
                + "Fix: give each its own name, [ProductEvent(\"...\")].");
        }
        var maps = generated
            .Where(d => d.AttributeType.FullName == "Levee.LeveeMapsAttribute")
            .Select(d => new VendorMap((string)d.ConstructorArguments[0].Value!, (string)d.ConstructorArguments[1].Value!, (int)d.ConstructorArguments[2].Value!))
            .Distinct()
            .ToList();
        // An adapter built before its generator published LeveeMaps (Metadata 2) says nothing of its statuses, which isn't none.
        var unmapped = roled
            .Where(a => a.GetCustomAttributesData().FirstOrDefault(d => d.AttributeType.FullName == "Levee.LeveeRoleAttribute") is { } role
                && role.ConstructorArguments is [{ Value: "Adapter" or "Infrastructure" }]
                && (role.NamedArguments.FirstOrDefault(n => n.MemberName == "Metadata").TypedValue.Value as int? ?? 0) < 2)
            .Select(a => a.GetName().Name!)
            .Order(StringComparer.Ordinal)
            .ToList();
        // What every process in reach keeps: a run of any of them may outlive the deploy.
        var processes = generated
            .Where(d => d.AttributeType.FullName == "Levee.LeveeProcessAttribute")
            .Select(d => Process((Type)d.ConstructorArguments[0].Value!, (string)d.ConstructorArguments[1].Value!))
            .GroupBy(p => p.Name, StringComparer.Ordinal)
            .Select(g => g.First())
            .OrderBy(p => p.Name, StringComparer.Ordinal)
            .ToList();
        // A line is declared beside an operation of its word (LEVEE154), so it's read from the assemblies whose operations are served.
        var access = Access(owners is null ? roled : roled.Where(a => owners.Contains(a.FullName)), views);
        return new(views, events) { Maps = maps, Unmapped = unmapped, Processes = processes, Access = access, Meters = Meters(roled) };
    }

    /// <summary>
    /// The meters the adapter-side assemblies in reach declare, each name once, as the Host's start holds them: one name declared
    /// unalike by two classes is refused, as the Host would refuse to start.
    /// </summary>
    private static List<MeterView> Meters(IEnumerable<Assembly> roled)
    {
        var declared = roled
            .Where(a => a.GetCustomAttributesData().FirstOrDefault(d => d.AttributeType.FullName == "Levee.LeveeRoleAttribute") is { ConstructorArguments: [{ Value: string role }] }
                && role is "Adapter" or "Infrastructure")
            .SelectMany(Types)
            .SelectMany(t => t.GetCustomAttributesData().Where(d => d.AttributeType.FullName == "Levee.MeterAttribute" && d.ConstructorArguments.Count == 2)
                .Select(d => (Declarer: t.FullName ?? t.Name, View: new MeterView((string)d.ConstructorArguments[0].Value!, (string)d.ConstructorArguments[1].Value!,
                    d.NamedArguments.FirstOrDefault(n => n.MemberName == "Recorded").TypedValue.Value is true))))
            .ToList();
        foreach (var meter in declared.GroupBy(m => m.View.Name, StringComparer.Ordinal).Where(g => g.Select(m => m.View).Distinct().Count() > 1))
        {
            throw new CliException($"The meter {meter.Key} is declared unalike by {string.Join(" and ", meter.Select(m => $"{m.Declarer} ({m.View.Unit}{(m.View.Recorded ? ", Recorded" : "")})"))}, "
                + "so the Host wouldn't start. Fix: declare it alike everywhere, or name the second its own meter.");
        }
        return [.. declared.Select(m => m.View).Distinct().OrderBy(m => m.Name, StringComparer.Ordinal)];
    }

    /// <summary>
    /// The lines of the words <paramref name="served"/> declare, each judged as the build judges it where it's declared: one line,
    /// once, beside an operation of its word; one that isn't is refused, as the build would have refused it.
    /// </summary>
    private static SortedDictionary<string, string> Access(IEnumerable<Assembly> owners, IReadOnlyList<OperationView> served)
    {
        var lines = new List<(string Word, string Line, string Assembly)>();
        foreach (var assembly in owners)
        {
            if (assembly.GetCustomAttributesData().Where(d => d.AttributeType.FullName == "Levee.AccessWordAttribute").ToList() is not { Count: > 0 } described)
            {
                continue;
            }
            var declared = Types(assembly)
                .Select(t => t.GetCustomAttributesData().FirstOrDefault(d => d.AttributeType.FullName == "Levee.OperationAttribute")?.ConstructorArguments)
                .Select(a => a is { Count: 2 } ? a[1].Value as string : null)
                .OfType<string>()
                .ToHashSet(StringComparer.Ordinal);
            var name = assembly.GetName().Name!;
            foreach (var attribute in described)
            {
                var (word, line) = (attribute.ConstructorArguments[0].Value as string, attribute.ConstructorArguments[1].Value as string);
                if (AccessLines.Unfit(word, line) is { } why)
                {
                    throw new CliException($"{name} describes the access word '{word}' by a line that can't be shown to a person consenting: {why}. "
                        + $"Fix: one line, written to them, [assembly: AccessWord(\"{(string.IsNullOrWhiteSpace(word) ? "<your.access>" : word)}\", \"<YourLine>\")] (LEVEE154).");
                }
                if (!declared.Contains(word!))
                {
                    throw new CliException($"{name} describes the access word '{word}', and no operation of {name} declares it. "
                        + $"Fix: move its [assembly: AccessWord] to the project whose own operations declare '{word}', or remove it if none does (LEVEE154).");
                }
                lines.Add((word!, line!, name));
            }
        }
        if (lines.GroupBy(l => l.Word, StringComparer.Ordinal).FirstOrDefault(g => g.Count() > 1) is { } twice)
        {
            var assemblies = twice.Select(l => l.Assembly).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
            throw new CliException($"The access word '{twice.Key}' is described {(assemblies.Count == 1 ? $"{twice.Count()} times in {assemblies[0]}" : $"in {string.Join(" and ", assemblies)}")}, "
                + $"and a person consenting reads one line for it. Fix: keep one [assembly: AccessWord(\"{twice.Key}\", \"<YourLine>\")] (LEVEE154).");
        }
        var words = served.Select(o => o.Access).ToHashSet(StringComparer.Ordinal);
        return new(lines.Where(l => words.Contains(l.Word)).ToDictionary(l => l.Word, l => l.Line, StringComparer.Ordinal), StringComparer.Ordinal);
    }

    /// <summary>A process as the generator wrote what its job keeps, named as the worker resolves a queued job's: its input's type and assembly.</summary>
    private static ProcessView Process(Type input, string written)
    {
        ProcessContractView? contract;
        try
        {
            contract = JsonSerializer.Deserialize<ProcessContractView>(written, LeveeJson.Options);
        }
        catch (JsonException e)
        {
            throw new CliException($"{input.FullName}'s process shape in its build isn't one this version of Levee ({Cli.Version}) reads ({e.Message}). Fix: build it with the version the tool is.");
        }
        if (contract is null)
        {
            throw new CliException($"{input.FullName}'s process shape in its build is null. Fix: build it with this version of Levee ({Cli.Version}), which writes it.");
        }
        return new ProcessView($"{input.FullName}, {input.Assembly.GetName().Name}", contract.Input, contract.Steps,
            contract.Types.OrderBy(t => t.Key, StringComparer.Ordinal).ToDictionary(t => t.Key, t => t.Value, StringComparer.Ordinal));
    }

    /// <summary>A declared event as the generator wrote its shape, named as the dispatcher names it: its attribute's name, or its type's.</summary>
    private static EventView Event(Type type, string written)
    {
        var declared = type.GetCustomAttributesData().FirstOrDefault(d => d.AttributeType.FullName == "Levee.ProductEventAttribute")
            ?? throw new CliException($"{type.FullName} has an event shape in its build but no [ProductEvent]: it's written by hand (LEVEE020).");
        EventContractView? contract;
        try
        {
            contract = JsonSerializer.Deserialize<EventContractView>(written, LeveeJson.Options);
        }
        catch (JsonException e)
        {
            throw new CliException($"{type.FullName}'s event shape in its build isn't one this version of Levee ({Cli.Version}) reads ({e.Message}). Fix: build it with the version the tool is.");
        }
        if (contract is null)
        {
            throw new CliException($"{type.FullName}'s event shape in its build is null. Fix: build it with this version of Levee ({Cli.Version}), which writes it.");
        }
        return new EventView(declared.ConstructorArguments is [{ Value: string name }] ? name : type.Name, contract.Type,
            contract.Types.OrderBy(t => t.Key, StringComparer.Ordinal).ToDictionary(t => t.Key, t => t.Value, StringComparer.Ordinal));
    }

    /// <summary>
    /// What an operation's events are called, as the dispatcher reads its <c>[ProductEvent]</c>: written only where it isn't the
    /// operation's own name, so a catalog with no event renamed or left out reads as it did before events.
    /// </summary>
    private static OperationEvent? EventOf(Type type, string name, bool internalRead)
    {
        var declared = type.GetCustomAttributesData().FirstOrDefault(d => d.AttributeType.FullName == "Levee.ProductEventAttribute");
        if (declared is null)
        {
            // What the platform sends itself is no event until it's marked one, as the dispatcher reads it.
            return internalRead ? OperationEvent.None : null;
        }
        if (declared.NamedArguments.Any(a => a.MemberName == "Ignore" && a.TypedValue.Value is true))
        {
            return OperationEvent.None;
        }
        // An internal read marked an event says so, even by its own name: what a diff holds its unmarking to.
        return declared.ConstructorArguments is [{ Value: string renamed }] && renamed != name ? new(renamed) : internalRead ? new(name) : null;
    }

    /// <summary>What the generator wrote of the operation's contract, which metadata alone can't say (a reference's nullability).</summary>
    private static ContractView Contract(Type type, string? written)
    {
        if (written is null)
        {
            throw new CliException($"{type.FullName}'s contract isn't in its build. Fix: build it with this version of Levee ({Cli.Version}), which writes it.");
        }
        try
        {
            return JsonSerializer.Deserialize<ContractView>(written, LeveeJson.Options)
                ?? throw new JsonException("it's null");
        }
        catch (JsonException e)
        {
            throw new CliException($"{type.FullName}'s contract in its build isn't one this version of Levee ({Cli.Version}) reads ({e.Message}). Fix: build it with the version the tool is.");
        }
    }

    /// <summary>A type by its name and its assembly's: two assemblies' types of one name are two, never one credited for the other.</summary>
    private static string Identity(Type type) => $"{type.FullName}, {type.Assembly.GetName().Name}";

    private static OperationView View(Type type, CustomAttributeData attribute, bool handled, IReadOnlyList<string> refusals, ContractView contract)
    {
        var named = attribute.NamedArguments.ToDictionary(a => a.MemberName, a => a.TypedValue.Value);
        var effects = named.TryGetValue("Effects", out var e) ? (Effects)Convert.ToInt32(e, System.Globalization.CultureInfo.InvariantCulture) : Effects.Read;
        var idempotency = named.TryGetValue("Idempotency", out var i) ? (Idempotency)Convert.ToInt32(i, System.Globalization.CultureInfo.InvariantCulture) : Idempotency.Safe;
        if (!Enum.IsDefined(idempotency) || (effects & ~(Effects.Read | Effects.Write | Effects.External)) != 0)
        {
            throw new CliException($"{type.FullName} declares effects or an idempotency Levee doesn't ({(int)effects}, {(int)idempotency}). Fix: build it with this version of Levee ({Cli.Version}).");
        }
        var streams = type.GetInterfaces().Any(t => t.IsGenericType && t.GetGenericTypeDefinition().FullName == "Levee.ISubscription`1");
        var errors = named.TryGetValue("Errors", out var declared) && declared is IReadOnlyCollection<CustomAttributeTypedArgument> codes
            ? codes.Select(c => (string)c.Value!).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList()
            : [];
        var name = (string)attribute.ConstructorArguments[0].Value!;
        return new OperationView(
            name,
            (string)attribute.ConstructorArguments[1].Value!,
            effects,
            idempotency,
            named.TryGetValue("Platform", out var p) && p is true,
            p is true ? OperationScope.Platform
                : named.TryGetValue("Unscoped", out var u) && u is true ? OperationScope.Unscoped
                : named.TryGetValue("CallerScoped", out var c) && c is true ? OperationScope.Caller
                : named.TryGetValue("Level", out var l) && Convert.ToInt32(l, System.Globalization.CultureInfo.InvariantCulture) == 1 ? OperationScope.Parent
                : OperationScope.Input,
            named.TryGetValue("Internal", out var internalValue) && internalValue is true,
            streams,
            handled,
            named.TryGetValue("Summary", out var s) && s is string summary ? summary : "",
            contract.Input,
            contract.Result,
            contract.Replayable,
            errors,
            refusals,
            contract.Types.OrderBy(t => t.Key, StringComparer.Ordinal).ToDictionary(t => t.Key, t => t.Value, StringComparer.Ordinal),
            EventOf(type, name, internalRead: named.TryGetValue("Internal", out var hidden) && hidden is true && Declared.ReadOnly(effects)),
            type.GetInterfaces().Any(t => t.FullName == "Levee.IVersionedOperation"),
            named.TryGetValue("Joins", out var j) ? (Join)Convert.ToInt32(j, System.Globalization.CultureInfo.InvariantCulture) : Join.None,
            named.TryGetValue("Holders", out var h) && Convert.ToInt32(h, System.Globalization.CultureInfo.InvariantCulture) is var holders
                && Enum.IsDefined((Holders)holders) ? (Holders)holders : Holders.Own,
            type.Assembly.GetName().Name!,
            type.GetCustomAttributesData().FirstOrDefault(d => d.AttributeType.FullName == "Levee.LeveeModuleOperationAttribute")?.ConstructorArguments[0].Value as string,
            named.TryGetValue("Destructive", out var destructive) && destructive is true,
            named.TryGetValue("EndsPartition", out var ends) && ends is true);
    }

    private static List<Restore> Restored(string depsJson, IReadOnlyList<string> folders)
    {
        List<Restore> found = [];
        try
        {
            using var deps = JsonDocument.Parse(File.ReadAllText(depsJson));
            if (!deps.RootElement.TryGetProperty("targets", out var targets) || !deps.RootElement.TryGetProperty("libraries", out var libraries))
            {
                return found;
            }
            foreach (var library in targets.EnumerateObject().SelectMany(t => t.Value.EnumerateObject()))
            {
                if (library.Value.TryGetProperty("runtime", out var runtime)
                    && libraries.TryGetProperty(library.Name, out var entry)
                    && entry.TryGetProperty("type", out var type) && type.GetString() == "package"
                    && entry.TryGetProperty("path", out var path) && path.GetString() is { } folder)
                {
                    found.AddRange(runtime.EnumerateObject().Select(asset => new Restore(Path.GetFileNameWithoutExtension(asset.Name), Path.Combine(folder, asset.Name),
                        folders.Select(f => Path.Combine(f, folder, asset.Name)).FirstOrDefault(File.Exists))));
                }
            }
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException)
        {
            // Not a deps.json the SDK wrote: the assemblies beside it are all there is to read.
        }
        return found;
    }

    private static string GlobalPackagesFolder() =>
        Environment.GetEnvironmentVariable("NUGET_PACKAGES") is { Length: > 0 } folder
            ? folder
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".nuget", "packages");

    /// <summary>
    /// The folders a project's restore put its packages in (its own NuGet.Config's included), from the assets file restore
    /// wrote: the one record of them, where the deps.json names only a path inside one.
    /// </summary>
    private static IReadOnlyList<string>? PackageFolders(string? assets)
    {
        if (assets is null || !File.Exists(assets))
        {
            return null;
        }
        try
        {
            using var file = JsonDocument.Parse(File.ReadAllText(assets));
            return file.RootElement.TryGetProperty("packageFolders", out var folders) && folders.ValueKind == JsonValueKind.Object
                ? [.. folders.EnumerateObject().Select(f => f.Name)]
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// One version of every shared framework beside the tool's runtime, an app's ASP.NET Core not being in its output: the
    /// runtime's own version where there is one, else the latest. Two versions of one framework load its core twice.
    /// </summary>
    internal static IEnumerable<string> Frameworks()
    {
        var runtime = RuntimeEnvironment.GetRuntimeDirectory().TrimEnd(Path.DirectorySeparatorChar);
        var shared = Path.GetDirectoryName(Path.GetDirectoryName(runtime));
        if (shared is null || !Directory.Exists(shared))
        {
            return Directory.GetFiles(runtime, "*.dll");
        }
        var running = Path.GetFileName(runtime);
        return Directory.GetDirectories(shared)
            .Select(framework => Directory.Exists(Path.Combine(framework, running))
                ? Path.Combine(framework, running)
                : Directory.GetDirectories(framework).MaxBy(v => Version.TryParse(Path.GetFileName(v).Split('-')[0], out var version) ? version : new Version()))
            .OfType<string>()
            .SelectMany(d => Directory.GetFiles(d, "*.dll"));
    }

    /// <summary>
    /// Whether the file is an assembly the generator gave a role (<c>LeveeRoleAttribute</c>), read from its metadata alone, so
    /// none of restore's other packages is loaded: only a roled assembly declares operations.
    /// </summary>
    internal static bool Roled(string path) => Declares(path, "LeveeRoleAttribute");

    /// <summary>Whether the assembly at <paramref name="path"/> is a module of Levee's own (<c>[assembly: LeveeModule]</c>), whose handlers it declares.</summary>
    internal static bool Moduled(string path) => Declares(path, "LeveeModuleAttribute");

    private static bool Declares(string path, string attributeName)
    {
        try
        {
            using var file = File.OpenRead(path);
            using var image = new PEReader(file);
            if (!image.HasMetadata)
            {
                return false;
            }
            var metadata = image.GetMetadataReader();
            if (!metadata.IsAssembly)
            {
                return false;
            }
            return metadata.GetAssemblyDefinition().GetCustomAttributes().Select(metadata.GetCustomAttribute).Any(attribute =>
            {
                var type = attribute.Constructor.Kind switch
                {
                    HandleKind.MemberReference => metadata.GetMemberReference((MemberReferenceHandle)attribute.Constructor).Parent,
                    HandleKind.MethodDefinition => metadata.GetMethodDefinition((MethodDefinitionHandle)attribute.Constructor).GetDeclaringType(),
                    _ => default,
                };
                return type.Kind switch
                {
                    HandleKind.TypeReference => metadata.GetTypeReference((TypeReferenceHandle)type) is var reference
                        && metadata.StringComparer.Equals(reference.Namespace, "Levee") && metadata.StringComparer.Equals(reference.Name, attributeName),
                    HandleKind.TypeDefinition => metadata.GetTypeDefinition((TypeDefinitionHandle)type) is var definition
                        && metadata.StringComparer.Equals(definition.Namespace, "Levee") && metadata.StringComparer.Equals(definition.Name, attributeName),
                    _ => false,
                };
            });
        }
        catch (BadImageFormatException)
        {
            return false;
        }
    }

    internal static IEnumerable<Type> Types(Assembly assembly)
    {
        try
        {
            return assembly.GetTypes();
        }
        catch (ReflectionTypeLoadException e)
        {
            return e.Types.OfType<Type>();
        }
    }

    /// <summary>Builds the project (unless told not to): its assembly, and the package folders its restore resolved.</summary>
    /// <param name="properties">Arguments the build was made with that move what it reads (<see cref="Check.Apart"/>).</param>
    /// <param name="directory">Where it's built, so the SDK that directory's global.json names builds it; the tool's own where null.</param>
    internal static async Task<Build> BuildAsync(string project, bool noBuild, CancellationToken ct, IReadOnlyList<string>? properties = null, string? directory = null)
    {
        // -getProperty alone only evaluates; with a target it reports the properties after running it, as JSON for two.
        string[] args = noBuild
            ? ["msbuild", project, .. Child.NoNodeReuse, .. properties ?? []]
            : ["build", project, "-t:Build", .. Child.NoBuildServers, .. properties ?? []];
        var ran = await Child.RunAsync(Child.Dotnet([.. args, "-getProperty:TargetPath", "-getProperty:ProjectAssetsFile", "-getProperty:LeveeRole", "-nologo"], directory),
            noBuild ? Child.Evaluate : Child.Build, ct);
        var (path, assets, role) = ran.Code == 0 ? Properties(ran.Output) : (null, null, null);
        if (path is null || !File.Exists(path))
        {
            throw new CliException($"Building {Path.GetFileName(project)} failed:{Environment.NewLine}{ran.Said}".TrimEnd());
        }
        return new Build(path, PackageFolders(assets), role);
    }

    /// <summary>What MSBuild reported: the JSON object it writes last, opening on a line of its own after anything else it said.</summary>
    private static (string? TargetPath, string? Assets, string? Role) Properties(string stdout)
    {
        var lines = stdout.ReplaceLineEndings("\n").Split('\n');
        var opens = Array.FindLastIndex(lines, l => l.TrimEnd() == "{");
        try
        {
            using var properties = JsonDocument.Parse(opens < 0 ? "{}" : string.Join('\n', lines[opens..]));
            return properties.RootElement.TryGetProperty("Properties", out var values)
                ? (Value(values, "TargetPath"), Value(values, "ProjectAssetsFile"), Value(values, "LeveeRole"))
                : (null, null, null);
        }
        catch (JsonException)
        {
            return (null, null, null);
        }

        static string? Value(JsonElement values, string name) =>
            values.TryGetProperty(name, out var value) && value.GetString() is { Length: > 0 } text ? text : null;
    }
}
