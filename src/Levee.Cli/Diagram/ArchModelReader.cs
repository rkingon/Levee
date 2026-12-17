using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Text.Json;

namespace Levee.Cli;

/// <summary>
/// The architecture model of a Host, read from its build as <c>dotnet levee catalog</c> reads it (nothing of the app runs):
/// the roled assemblies it references and what they declare, its migrations' tables, and, where it was found in a
/// solution, the projects there that don't reach it by reference (its webs, clients and Tool).
/// </summary>
internal static class ArchModelReader
{
    private const string NoPolicy = "the access policy is the app's code (IAccessPolicy), deciding at run time";
    private const string NoEnqueues = "the jobs a handler enqueues aren't published";
    private const string NoWrites = "the tables a handler writes aren't published: it writes through the unit of work";
    private const string NoCalls = "the operations a client sends aren't published";
    private const string NoPackages = "a Contracts package's references aren't read: project references are";
    private const string NoDevChoice = "it declares no dev choice, and nothing in its project stands in for it";

    private static readonly string[] ActsNames = ["reads", "idempotently", "bykey", "once"];
    private static readonly string[] Lifetimes = ["scoped", "singleton"];

    /// <summary>
    /// The model of <paramref name="host"/>: a Host's .csproj or the directory holding it (built unless
    /// <paramref name="noBuild"/>), a Host's assembly, or a build's directory holding one Host; by default the app's one Host.
    /// </summary>
    /// <param name="properties">What every build and evaluation is run with (<c>-p:Configuration=Release</c>), so each reads the same build.</param>
    /// <remarks>Every build and evaluation runs in <paramref name="workingDirectory"/>, so the SDK its global.json names builds it.</remarks>
    public static async Task<ArchModel> ReadAsync(string? host, string workingDirectory, bool noBuild, CancellationToken ct, IReadOnlyList<string>? properties = null)
    {
        properties ??= [];
        var target = host is null ? null : Path.GetFullPath(host, workingDirectory);
        var project = Project(host, workingDirectory);
        var build = project is not null ? await CatalogCommand.BuildAsync(project, noBuild, ct, properties, workingDirectory)
            : File.Exists(target) ? new CatalogCommand.Build(target!, null, RoleOf(target!))
            : Directory.Exists(target) ? OneHost(target!)
            : throw new CliException($"{target} isn't a project, an assembly or a directory.");
        // However it's named, what's read is one Host's build: another role's catalog would be read as if it were served.
        if (build.Role is not "Host")
        {
            throw new CliException($"{Path.GetFileName(project ?? build.Target)} is {(build.Role is { } role ? $"a {role}" : "of no role")}, and the diagram is a Host's: "
                + "what it serves, references and migrates. Fix: name a Host's .csproj or its assembly (<LeveeRole>Host</LeveeRole>).");
        }
        return await ReadAsync(build, project is null ? null : SolutionOf(project), noBuild, properties, ct, project is null ? null : workingDirectory);
    }

    /// <summary>A build's directory may hold several roots, whose catalogs would read as one; the model is one Host's.</summary>
    private static CatalogCommand.Build OneHost(string directory)
    {
        var hosts = Directory.GetFiles(directory, "*.dll").Where(p => RoleOf(p) == "Host").Order(StringComparer.Ordinal).ToList();
        return hosts switch
        {
            [var one] => new CatalogCommand.Build(one, null, "Host"),
            [] => throw new CliException($"{directory} holds no Host's assembly. Fix: name the Host's project or its assembly."),
            _ => throw new CliException($"{directory} holds {hosts.Count} Hosts' assemblies ({string.Join(", ", hosts.Select(Path.GetFileName))}). Fix: name the one to draw: "
                + $"dotnet levee diagram {hosts[0]}"),
        };
    }

    /// <summary>
    /// The Host project <paramref name="host"/> names: its .csproj, or a directory holding only it; by default the app's
    /// one Host. Null where it names an assembly or a build's directory, which are read as built.
    /// </summary>
    public static string? Project(string? host, string workingDirectory)
    {
        var target = host is null ? null : Path.GetFullPath(host, workingDirectory);
        return target switch
        {
            null => Files.OneProjectOf(Files.AppRoot(workingDirectory), "Host", "name the one to draw: dotnet levee diagram <its .csproj>"),
            _ when target.EndsWith(".csproj", StringComparison.Ordinal) => target,
            _ when Directory.Exists(target) && Directory.GetFiles(target, "*.csproj") is [var only] => only,
            _ when Directory.Exists(target) && Directory.GetFiles(target, "*.csproj") is [var first, ..] =>
                throw new CliException($"{target} holds several projects. Fix: name the Host's: dotnet levee diagram {first}"),
            _ => null,
        };
    }

    /// <param name="solution">The solution the Host's project was found in: its projects outside the Host's references are read too.</param>
    /// <param name="directory">Where its Tool is built and its solution's projects evaluated.</param>
    public static async Task<ArchModel> ReadAsync(CatalogCommand.Build build, string? solution, bool noBuild, IReadOnlyList<string> properties, CancellationToken ct,
        string? directory = null)
    {
        var catalog = CatalogCommand.Read(build);
        var graph = CatalogCommand.Graph(build.Target, build.Packages).Order(StringComparer.Ordinal).ToList();
        var hostName = Path.GetFileNameWithoutExtension(build.Target);
        var roled = graph.Where(CatalogCommand.Roled).ToList();
        var assemblies = Assemblies(graph, roled);
        var served = catalog.Operations.Select(o => o.Assembly).Where(a => assemblies.Any(x => x.Name == a && x.Role == "Contracts"))
            .ToHashSet(StringComparer.Ordinal);

        var roles = assemblies.Select(a => new RoleView(a.Name, a.Role, "host", a.References, a.Vendors)).ToList();
        var clients = assemblies.Where(a => a.Role is "Client" or "Web")
            .Select(a => Client(a.Name, a.Role, a.Process, a.Reaches.Where(served.Contains))).ToList();
        var installers = MigrationTables.Installers.From(graph);
        var read = roled.Select(r => MigrationTables.Read(r, installers)).ToList();
        var tables = read.SelectMany(r => r.Nodes).ToList();
        var inventories = read.SelectMany(r => r.Inventories).ToList();

        if (solution is not null)
        {
            var inGraph = assemblies.Select(a => a.Name).ToHashSet(StringComparer.Ordinal);
            using var evaluating = new SemaphoreSlim(Environment.ProcessorCount);
            var projects = await Task.WhenAll(Files.SolutionProjects(solution).Order(StringComparer.Ordinal).Select(async p =>
            {
                await evaluating.WaitAsync(ct);
                try
                {
                    return await EvaluateAsync(p, properties, directory, ct);
                }
                finally
                {
                    evaluating.Release();
                }
            }));
            var byPath = projects.ToDictionary(p => p.Path, StringComparer.Ordinal);
            foreach (var project in projects.Where(p => !inGraph.Contains(p.AssemblyName) && p.Role is "Client" or "Web" or "Tool"))
            {
                var reached = Reached(project, byPath);
                // A solution may hold more than one app (a repository's samples beside its own): only what reaches this Host's build is its.
                if (!reached.Overlaps(inGraph))
                {
                    continue;
                }
                roles.Add(new(project.AssemblyName, project.Role!, "solution",
                    [.. project.References.Select(r => byPath.GetValueOrDefault(r)).OfType<Evaluated>().Where(r => r.Role is not null).Select(r => r.AssemblyName)
                        .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)], []));
                if (project.Role is "Client" or "Web")
                {
                    clients.Add(Client(project.AssemblyName, project.Role, project.Process, reached.Where(served.Contains)));
                }
                else
                {
                    // A Tool's own migrations are its own: the Adapters it shares with the Host are read once, as the Host's.
                    CatalogCommand.Build tool;
                    try
                    {
                        tool = await CatalogCommand.BuildAsync(project.Path, noBuild, ct, properties, directory);
                    }
                    catch (CliException) when (noBuild)
                    {
                        // Left out, its tables would read as tables the app doesn't have.
                        throw new CliException($"{project.AssemblyName} isn't built, and its migrations make tables of the app's database. "
                            + "Fix: build the app first (dotnet build), or run without --no-build.");
                    }
                    var tooled = MigrationTables.Read(tool.Target, CatalogCommand.Graph(tool.Target, tool.Packages));
                    tables.AddRange(tooled.Nodes);
                    inventories.AddRange(tooled.Inventories);
                }
            }
        }

        var operations = catalog.Operations.Where(o => !o.Streams).Select(o => new OperationNode(o.Name, o.Assembly, o.Access, CatalogNames.Of(o.Effects),
            CatalogNames.Of(o.Idempotency), CatalogNames.Of(o.Scope), o.Internal, o.Handled, o.Versioned, o.Summary, o.Errors,
            o.Event is null ? null : o.Event.Name ?? "none",
            Evidence.Unknown<IReadOnlyList<string>>(NoPolicy), Evidence.Unknown<IReadOnlyList<string>>(NoEnqueues), Evidence.Unknown<IReadOnlyList<string>>(NoWrites)))
            .OrderBy(o => o.Name, StringComparer.Ordinal).ToList();
        var subscriptions = catalog.Operations.Where(o => o.Streams)
            .Select(o => new SubscriptionNode(o.Name, o.Assembly, o.Access, CatalogNames.Of(o.Scope), o.Result.ToString(), Evidence.Unknown<IReadOnlyList<string>>(NoPolicy)))
            .OrderBy(s => s.Name, StringComparer.Ordinal).ToList();
        // The Host side's: the module alone (Levee.Identity) is in every build that composes the app's context, a worker's too.
        var signIn = graph.Any(p => Path.GetFileNameWithoutExtension(p) == "Levee.Identity.Host")
            ? Evidence.Unknown<IReadOnlyList<string>>("configured at run time by the Host's AddLeveeHost(host => host.Identity(...)) options; the build doesn't record which configuration runs")
            : Evidence.Of<IReadOnlyList<string>>([], "Levee.Identity.Host isn't in the Host's build");

        return new ArchModel(
            ArchModel.Version,
            new HostView(hostName, solution is null ? null : Path.GetFileName(solution)),
            [.. roles.OrderBy(r => r.Assembly, StringComparer.Ordinal)],
            Modules(hostName, roles.Select(r => r.Assembly), assemblies),
            operations,
            subscriptions,
            [.. assemblies.SelectMany(a => a.Ports).OrderBy(p => p.Port, StringComparer.Ordinal).ThenBy(p => p.Assembly, StringComparer.Ordinal)],
            [.. tables.OrderBy(t => t.Context, StringComparer.Ordinal).ThenBy(t => t.Name, StringComparer.Ordinal).ThenBy(t => t.Assembly, StringComparer.Ordinal)],
            [.. inventories.OrderBy(i => i.Context, StringComparer.Ordinal).ThenBy(i => i.Assembly, StringComparer.Ordinal)],
            [.. clients.OrderBy(c => c.Assembly, StringComparer.Ordinal)],
            signIn);
    }

    private static ClientNode Client(string assembly, string role, bool process, IEnumerable<string> contracts) =>
        new(assembly, role, process, [.. contracts.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)],
            Evidence.Unknown<IReadOnlyList<string>>(NoPackages), Evidence.Unknown<IReadOnlyList<string>>(NoCalls));

    /// <summary>
    /// The modules a module's projects are named for (docs/modules.md): with the app named as its Host is, minus its last
    /// part (<c>Ledger</c> for <c>Ledger.Host</c>), <c>Ledger.&lt;Part&gt;</c> is the app's own and <c>Ledger.&lt;Module&gt;.&lt;Part&gt;</c>
    /// the module's. A name of any other shape is in none: the convention says nothing of it.
    /// </summary>
    private static List<ModuleView> Modules(string host, IEnumerable<string> names, List<Read> assemblies)
    {
        var app = host.LastIndexOf('.') is > 0 and var dot ? host[..dot] : host;
        var modules = new SortedDictionary<string, SortedSet<string>>(StringComparer.Ordinal);
        foreach (var name in names)
        {
            if (!name.StartsWith(app + ".", StringComparison.Ordinal))
            {
                continue;
            }
            var parts = name[(app.Length + 1)..].Split('.');
            var module = parts.Length switch { 1 => app, 2 => parts[0], _ => null };
            if (module is not null)
            {
                (modules.TryGetValue(module, out var set) ? set : modules[module] = new(StringComparer.Ordinal)).Add(name);
            }
        }
        return [.. modules.Select(m => new ModuleView(m.Key, [.. m.Value],
            [.. assemblies.Where(a => a.MapsModulesIn.Overlaps(m.Value)).Select(a => a.Name).Order(StringComparer.Ordinal)],
            m.Key == app ? $"named {app}.<Part>: the app's own projects" : $"named {app}.{m.Key}.<Part>, as a module's projects are (docs/modules.md)"))];
    }

    /// <summary>A roled assembly of the Host's build, as its metadata declares it.</summary>
    private sealed record Read(string Name, string Role, bool Process, IReadOnlyList<string> References, IReadOnlySet<string> Reaches,
        IReadOnlyList<VendorView> Vendors, IReadOnlyList<PortNode> Ports, IReadOnlySet<string> MapsModulesIn);

    private static List<Read> Assemblies(List<string> graph, List<string> roled)
    {
        using var context = new MetadataLoadContext(new PathAssemblyResolver([.. CatalogCommand.Frameworks(), .. graph]));
        var loaded = roled.Select(context.LoadFromAssemblyPath).ToList();
        var names = loaded.Select(a => a.GetName().Name!).ToHashSet(StringComparer.Ordinal);
        var adapts = loaded
            .SelectMany(a => a.GetCustomAttributesData().Where(d => d.AttributeType.FullName == "Levee.LeveeAdaptsAttribute")
                .Select(d => (Port: ((Type)d.ConstructorArguments[0].Value!).FullName!, Adapter: new AdapterNode(a.GetName().Name!, d.ConstructorArguments[1].Value as string,
                    Named(Lifetimes, d.ConstructorArguments[2].Value)))))
            .ToLookup(x => x.Port, x => x.Adapter, StringComparer.Ordinal);
        var direct = loaded.ToDictionary(a => a.GetName().Name!, a => a.GetReferencedAssemblies().Select(r => r.Name!).Where(names.Contains).ToList(), StringComparer.Ordinal);
        return [.. loaded.Select(a =>
        {
            var name = a.GetName().Name!;
            var role = a.GetCustomAttributesData().First(d => d.AttributeType.FullName == "Levee.LeveeRoleAttribute").ConstructorArguments[0].Value as string ?? "";
            var types = CatalogCommand.Types(a).ToList();
            return new Read(name, role, a.EntryPoint is not null,
                [.. direct[name].Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)],
                Closure(name, direct),
                Vendors(types),
                Ports(name, types, adapts),
                a.GetCustomAttributesData().Where(d => d.AttributeType.FullName == "Levee.EntityFrameworkCore.LeveeMapsModuleAttribute")
                    .Select(d => ((Type)d.ConstructorArguments[0].Value!).Assembly.GetName().Name!).ToHashSet(StringComparer.Ordinal));
        }).OrderBy(r => r.Name, StringComparer.Ordinal)];
    }

    private static HashSet<string> Closure(string from, Dictionary<string, List<string>> direct)
    {
        var reached = new HashSet<string>(StringComparer.Ordinal);
        var pending = new Queue<string>([from]);
        while (pending.TryDequeue(out var at))
        {
            foreach (var next in direct.GetValueOrDefault(at) ?? [])
            {
                if (reached.Add(next))
                {
                    pending.Enqueue(next);
                }
            }
        }
        return reached;
    }

    internal static List<VendorView> Vendors(List<Type> types)
    {
        // A stand-in answers a provider of its own project (LEVEE205): its scenarios are a run's choice, not the declaration.
        var stoodIn = types
            .SelectMany(t => t.GetCustomAttributesData().Where(d => d.AttributeType.FullName == "Levee.Http.StandInAttribute"
                && d.ConstructorArguments is [{ Value: Type }] && !d.NamedArguments.Any(n => n.MemberName == "Scenario" && n.TypedValue.Value is not null)))
            .Select(d => ((Type)d.ConstructorArguments[0].Value!).FullName)
            .ToHashSet(StringComparer.Ordinal);
        return [.. types
            .Select(t => (Type: t, Provider: t.GetCustomAttributesData().FirstOrDefault(d => d.AttributeType.FullName == "Levee.Http.ProviderAttribute")))
            .Where(x => x.Provider is { ConstructorArguments: [{ Value: string }] })
            .Select(x =>
            {
                var actions = ProviderActionSet.Of(x.Type)
                    .Select(m => (Method: m, Action: m.GetCustomAttributesData().First(d => d.AttributeType.FullName == ProviderActionSet.ActionAttribute)))
                    .Where(a => a.Action is { ConstructorArguments: [{ Value: string }, _] })
                    .ToList();
                var delivered = ProviderActionSet.AllDelivered(x.Type);
                return new VendorView((string)x.Provider!.ConstructorArguments[0].Value!,
                    [.. actions.Select(a => new ActionView((string)a.Action!.ConstructorArguments[0].Value!, Named(ActsNames, a.Action.ConstructorArguments[1].Value)))
                        .OrderBy(a => a.Name, StringComparer.Ordinal)],
                    DevChoiceOf(x.Provider.NamedArguments.FirstOrDefault(n => n.MemberName == "Dev").TypedValue.Value is int dev ? dev : 0,
                        x.Provider.NamedArguments.FirstOrDefault(n => n.MemberName == "Because").TypedValue.Value as string,
                        stoodIn.Contains(x.Type.FullName!), delivered));
            })
            .OrderBy(v => v.Provider, StringComparer.Ordinal)];
    }

    // Levee.Http.DevUses, by value: 0 is undeclared.
    private static readonly DevUse[] DevUsesByValue = [DevUse.StandIn, DevUse.Sandbox, DevUse.Local, DevUse.Real, DevUse.Off, DevUse.Drop];

    /// <summary>What a provider uses in development, as its <c>[Provider]</c> declares it, else as its project answers it.</summary>
    /// <param name="dev">Its <c>Dev</c>, as <c>Levee.Http.DevUses</c>' value.</param>
    internal static Evidence<DevChoice> DevChoiceOf(int dev, string? because, bool stoodIn, bool delivered)
    {
        // A delivery is captured before any stand-in is asked, so a stand-in, declared or not, beside actions that all deliver answers none of them.
        if (dev is 0 or 1 && delivered)
        {
            return Evidence.Of(new DevChoice(DevUse.Captured, null), "every action a delivery ([Delivers]), captured into the dev inbox");
        }
        if (dev > 0 && dev <= DevUsesByValue.Length)
        {
            var uses = DevUsesByValue[dev - 1];
            return Evidence.Of(new DevChoice(uses, uses == DevUse.Real ? because : null), $"[Provider(Dev = DevUses.{uses})]");
        }
        if (dev != 0)
        {
            return Evidence.Unknown<DevChoice>($"it declares a dev choice this tool doesn't know (DevUses {dev})");
        }
        return stoodIn ? Evidence.Of(new DevChoice(DevUse.StandIn, null), "the [StandIn] its project declares for it")
            : Evidence.Unknown<DevChoice>(NoDevChoice);
    }

    private static List<PortNode> Ports(string assembly, List<Type> types, ILookup<string, AdapterNode> adapts) =>
        [.. types
            .Where(t => t.IsInterface && IsPort(t))
            .Select(t =>
            {
                var port = t.GetCustomAttributesData().FirstOrDefault(d => d.AttributeType.FullName == "Levee.PortAttribute");
                var selectedBy = port?.NamedArguments.FirstOrDefault(n => n.MemberName == "SelectedBy").TypedValue.Value as string;
                List<AdapterNode> adapters = [.. adapts[t.FullName!].OrderBy(a => a.Assembly, StringComparer.Ordinal).ThenBy(a => a.Name, StringComparer.Ordinal)];
                var chosen = selectedBy is not null
                    ? Evidence.Unknown<string>($"the setting {selectedBy} names it, at run time")
                    : adapters switch
                    {
                        [var one] => Evidence.Of(one.Name ?? one.Assembly, "the one adapter of it in the Host's build"),
                        [] => Evidence.Unknown<string>("no adapter of it in the Host's build"),
                        _ => Evidence.Unknown<string>("several adapters of it and no setting naming one"),
                    };
                return new PortNode(t.FullName!, assembly, selectedBy, adapters, chosen);
            })];

    // As the analyzers know a port: an interface marked [Port], or one deriving IRepository<T> (never IRepository<T> itself).
    private static bool IsPort(Type type)
    {
        if (type.IsGenericTypeDefinition && type.FullName == "Levee.IRepository`1")
        {
            return false;
        }
        try
        {
            return type.GetCustomAttributesData().Any(d => d.AttributeType.FullName == "Levee.PortAttribute")
                || type.GetInterfaces().Any(i => i.IsGenericType && i.GetGenericTypeDefinition().FullName == "Levee.IRepository`1");
        }
        catch (FileNotFoundException)
        {
            return false;
        }
    }

    private static string Named(string[] names, object? value) =>
        Convert.ToInt32(value, System.Globalization.CultureInfo.InvariantCulture) is var i && i >= 0 && i < names.Length ? names[i]
            : Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture) ?? "";

    /// <summary>The solution at or above <paramref name="project"/> that lists it: the app it's a Host of.</summary>
    private static string? SolutionOf(string project)
    {
        for (var dir = new DirectoryInfo(Path.GetDirectoryName(project)!); dir is not null; dir = dir.Parent)
        {
            if (!dir.EnumerateFiles("*.slnx").Any() && !dir.EnumerateFiles("*.sln").Any())
            {
                continue;
            }
            var solution = Files.Solution(dir.FullName);
            return Files.SolutionProjects(solution).Contains(Path.GetFullPath(project), StringComparer.Ordinal) ? solution : null;
        }
        return null;
    }

    /// <summary>An assembly's <c>LeveeRole</c>, from its metadata alone; null for one with none.</summary>
    private static string? RoleOf(string path)
    {
        try
        {
            using var file = File.OpenRead(path);
            using var image = new PEReader(file);
            if (!image.HasMetadata || image.GetMetadataReader() is not { IsAssembly: true } metadata)
            {
                return null;
            }
            foreach (var attribute in metadata.GetAssemblyDefinition().GetCustomAttributes().Select(metadata.GetCustomAttribute))
            {
                var type = attribute.Constructor.Kind == HandleKind.MemberReference
                    ? Il.Names.Of(metadata, metadata.GetMemberReference((MemberReferenceHandle)attribute.Constructor).Parent)
                    : Il.Names.Of(metadata, (MethodDefinitionHandle)attribute.Constructor);
                if (type == "Levee.LeveeRoleAttribute" && attribute.DecodeValue(Il.Names.Instance).FixedArguments is [{ Value: string role }, ..])
                {
                    return role;
                }
            }
            return null;
        }
        catch (BadImageFormatException)
        {
            return null;
        }
    }

    /// <param name="References">Its project references as evaluated (conditions and imports applied), but those whose assembly the build doesn't reference.</param>
    private sealed record Evaluated(string Path, string? Role, string AssemblyName, bool Process, IReadOnlyList<string> References);

    private static async Task<Evaluated> EvaluateAsync(string project, IReadOnlyList<string> properties, string? directory, CancellationToken ct)
    {
        var ran = await Child.RunAsync(Child.Dotnet(["msbuild", project, .. Child.NoNodeReuse, .. properties, "-getProperty:LeveeRole", "-getProperty:OutputType",
            "-getProperty:AssemblyName", "-getItem:ProjectReference", "-nologo"], directory), Child.Evaluate, ct);
        if (ran.Code != 0)
        {
            throw new CliException($"Reading {System.IO.Path.GetFileName(project)} failed:{Environment.NewLine}{ran.Said}".TrimEnd());
        }
        var lines = ran.Output.ReplaceLineEndings("\n").Split('\n');
        var opens = Array.FindLastIndex(lines, l => l.TrimEnd() == "{");
        try
        {
            using var evaluated = JsonDocument.Parse(opens < 0 ? "{}" : string.Join('\n', lines[opens..]));
            var root = evaluated.RootElement;
            string? Property(string name) => root.TryGetProperty("Properties", out var p) && p.TryGetProperty(name, out var v) && v.GetString() is { Length: > 0 } s ? s : null;
            var references = root.TryGetProperty("Items", out var items) && items.TryGetProperty("ProjectReference", out var refs)
                ? refs.EnumerateArray()
                    .Where(r => !(r.TryGetProperty("ReferenceOutputAssembly", out var output) && string.Equals(output.GetString(), "false", StringComparison.OrdinalIgnoreCase)))
                    .Select(r => r.TryGetProperty("FullPath", out var full) ? full.GetString() : null)
                    .OfType<string>()
                    .Select(System.IO.Path.GetFullPath)
                    .Order(StringComparer.Ordinal)
                    .ToList()
                : [];
            return new(project, Property("LeveeRole"), Property("AssemblyName") ?? System.IO.Path.GetFileNameWithoutExtension(project),
                Property("OutputType") is "Exe" or "WinExe", references);
        }
        catch (JsonException)
        {
            throw new CliException($"Reading {System.IO.Path.GetFileName(project)} failed: MSBuild said nothing it reads.{Environment.NewLine}{ran.Said}".TrimEnd());
        }
    }

    /// <summary>The assemblies a project's references reach, transitively, as each project evaluates its own.</summary>
    private static HashSet<string> Reached(Evaluated project, Dictionary<string, Evaluated> byPath)
    {
        var reached = new HashSet<string>(StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var pending = new Queue<string>(project.References);
        while (pending.TryDequeue(out var path))
        {
            if (!seen.Add(path) || !byPath.TryGetValue(path, out var next))
            {
                continue;
            }
            reached.Add(next.AssemblyName);
            foreach (var reference in next.References)
            {
                pending.Enqueue(reference);
            }
        }
        return reached;
    }
}
