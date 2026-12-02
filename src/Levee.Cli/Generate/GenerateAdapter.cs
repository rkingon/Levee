using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Levee.Cli;

/// <summary>
/// <c>dotnet levee generate adapter</c>: a vendor's adapter of a port, from the port's own signatures read from its build,
/// over the provider client, wired where the app composes and selected by the port's setting, with a test over a fake of
/// the vendor's wire. What's left is what only the vendor's documentation or the product knows.
/// </summary>
[Brief("A vendor's API over HTTP",
    Shape = "`dotnet levee generate adapter Acme --port IPrices --transport http --acts reads` writes the port's adapter over a typed provider client, its registration and selection, and a test over a fake of the vendor's wire, red until the vendor's answer is mapped; previewed until `--write`, and never over an edit.",
    Doc = "docs/providers.md#Scaffolding an adapter")]
internal static partial class GenerateAdapter
{
    public const string Command = "generate adapter";

    public static async Task WriteAsync(Args args, string workingDirectory, TextWriter output, CancellationToken ct)
    {
        var name = args.Positional(1, "the vendor's name (AcmePrices)");
        if (!TypeName().IsMatch(name))
        {
            throw new CliException($"'{name}' isn't a vendor's name: PascalCase, like AcmePrices.");
        }
        var portName = args.Required("port", "the port it serves, as Application declares it (IHomePrices)");
        if (args.Required("transport", "how the vendor is reached: http, through Levee.Http's provider client") is not "http")
        {
            throw new CliException("--transport is http: a vendor's API over HTTP, through Levee.Http's provider client, is the one Levee scaffolds.");
        }
        if (args.Required("acts", "what each of the vendor's actions does there, the one thing the build can't tell: reads") is not "reads")
        {
            throw new CliException("--acts is reads: an action that changes the vendor's state (Acts.Idempotently, Acts.ByKey) is sent only from the handler "
                + "of an External operation, and a test of the adapter alone runs in none, so Levee scaffolds a vendor's reads. "
                + "Fix: scaffold the reads, then declare the action that acts by hand (docs/providers.md#Every action is sent again).");
        }

        var root = Files.AppRoot(workingDirectory);
        var port = await FindPortAsync(root, portName, args.Flag("no-build"), ct);
        var adapters = Destination(root, workingDirectory, "Adapter", args.Option("project"), "--project", "the Adapter project it's written in");
        if (!References(File.ReadAllText(adapters), port.Project))
        {
            throw new CliException($"{Path.GetFileName(adapters)} doesn't reference {Path.GetFileName(port.Project)}, which declares {port.Name}. "
                + $"Fix: add <ProjectReference Include=\"{Relative(Path.GetDirectoryName(adapters)!, port.Project)}\" /> to it, or name the Adapter project that does (--project).");
        }
        var tests = Files.ProjectsOf(root, "Test") is { Count: 0 } && args.Option("tests") is null
            ? null
            : Destination(root, workingDirectory, "Test", args.Option("tests"), "--tests", "the Test project its test is written in");
        var xunit = tests is null ? false : await XunitAsync(tests, ct);
        var scaffold = new Scaffold(name, port, Files.RootNamespace(adapters), tests is null ? null : Files.RootNamespace(tests), args.Flag("billed"), xunit);
        var adapterFile = Path.Combine(Path.GetDirectoryName(adapters)!, $"{name}.cs");
        var testFile = tests is null ? null : Path.Combine(Path.GetDirectoryName(tests)!, $"{name}Tests.cs");
        var serving = await ServingAsync(root, port, args.Flag("no-build"), ct);
        var own = serving.FirstOrDefault(s => s.Project == adapters && s.Type == $"{scaffold.Namespace}.{scaffold.AdapterClass}");
        Theirs(root, adapterFile, testFile, scaffold, port, own is not null);
        Competing(serving.Where(s => s != own).ToList(), scaffold, port);

        var plan = new Plan(root);
        plan.Create(adapterFile, scaffold.Adapter());
        if (!ReferencesHttp(File.ReadAllText(adapters)))
        {
            var packages = Central(adapters, root);
            plan.Edit(adapters, text => AddItem(text, "PackageReference", packages is null
                ? $"""<PackageReference Include="Levee.Http" Version="{LeveeVersion(text)}" />"""
                : """<PackageReference Include="Levee.Http" />"""));
            if (packages is not null)
            {
                plan.Edit(packages, text => AddPackageVersion(text, "Levee.Http"));
            }
        }
        if (tests is not null)
        {
            plan.Create(testFile!, scaffold.Test());
            plan.Edit(tests, text => References(text, adapters) ? text
                : AddItem(text, "ProjectReference", $"""<ProjectReference Include="{Relative(Path.GetDirectoryName(tests)!, adapters)}" />"""));
            // The test fakes the vendor's wire with Levee.Testing's, and a billed action's asserts what Levee.Testing recorded of its send.
            if (!ReferencesTesting(File.ReadAllText(tests)))
            {
                var packages = Central(tests, root);
                plan.Edit(tests, text => AddItem(text, "PackageReference", packages is null
                    ? $"""<PackageReference Include="Levee.Testing" Version="{LeveeVersion(text)}" />"""
                    : """<PackageReference Include="Levee.Testing" />"""));
                if (packages is not null)
                {
                    plan.Edit(packages, text => AddPackageVersion(text, "Levee.Testing"));
                }
            }
        }
        List<string> left = [];
        // The adapter's setup is registered by its project's own generated registration: a root need only reference the project.
        var roots = Files.ProjectsOf(root, "Composition") is { Count: > 0 } compositions ? compositions : Files.ProjectsOf(root, "Host");
        var unreferenced = roots.Where(r => !References(File.ReadAllText(r), adapters)).ToList();
        if (roots.Count == 1 && unreferenced.Count == 1)
        {
            plan.Edit(roots[0], text => AddItem(text, "ProjectReference", $"""<ProjectReference Include="{Relative(Path.GetDirectoryName(roots[0])!, adapters)}" />"""));
        }
        else if (unreferenced.Count > 0)
        {
            left.Add($"Reference {Path.GetFileName(adapters)} from each of {string.Join(", ", unreferenced.Select(Path.GetFileNameWithoutExtension))} that serves {port.Name}: it's composed wherever it's referenced.");
        }
        var hosts = Files.ProjectsOf(root, "Host");
        if (port.SelectedBy is { } setting)
        {
            var settings = hosts is [var host] ? Path.Combine(Path.GetDirectoryName(host)!, "appsettings.json") : null;
            var selection = settings is not null && File.Exists(settings)
                ? Select(settings, setting, scaffold.AdapterName, port.Default, plan.Display(settings))
                : new Selection(null, $"{setting} chooses {port.Name}'s adapter: set it to {scaffold.AdapterName} in each Host's configuration that uses {name}.");
            if (selection.Edit is not null)
            {
                plan.Edit(settings!, selection.Edit);
            }
            if (selection.Note is not null)
            {
                left.Add(selection.Note);
            }
        }

        var write = args.Flag("write");
        if (!write)
        {
            await output.WriteLineAsync($"{name}, {port.Name}'s adapter over HTTP. What it writes:");
            foreach (var change in plan.Changes)
            {
                await output.WriteLineAsync();
                foreach (var line in UnifiedDiff(plan.Display(change.Path), change.Before, change.After))
                {
                    await output.WriteLineAsync(line);
                }
            }
            await output.WriteLineAsync();
        }
        else
        {
            plan.Write();
        }
        foreach (var change in plan.Changes)
        {
            await output.WriteLineAsync($"  {(change.Before is null ? "create" : "update")}  {plan.Display(change.Path)}");
        }
        foreach (var kept in plan.Kept)
        {
            await output.WriteLineAsync($"  keep    {plan.Display(kept)} (it isn't what this writes: an edit is never overwritten)");
        }
        if (!write)
        {
            await output.WriteLineAsync(plan.Changes.Count == 0 ? "\nNothing to write." : "\nNothing was written: run it again with --write to write it.");
        }
        await output.WriteLineAsync($"\nLeft for you, from {name}'s documentation and the product:");
        foreach (var line in left.Concat(scaffold.Left(plan.Display(adapterFile), tests is not null)))
        {
            await output.WriteLineAsync($"  - {line}");
        }
    }

    /// <summary>The port as its build declares it, every method the adapter implements with its C# signature.</summary>
    internal sealed record Port(string Name, string FullName, string Namespace, string Project, string? SelectedBy, string? Default, bool Many,
        IReadOnlyList<PortMethod> Methods, IReadOnlyList<string> Namespaces, IReadOnlySet<string> Shadowed)
    {
        public bool Selected => SelectedBy is not null;
    }

    /// <param name="Returns">As C# writes it: <c>Task&lt;Result&lt;HomePrice&gt;&gt;</c>.</param>
    /// <param name="Result">What its <c>Result</c> carries: <c>HomePrice</c>.</param>
    internal sealed record PortMethod(string Name, string Returns, bool ValueTask, string Result, IReadOnlyList<PortParameter> Parameters);

    internal sealed record PortParameter(string Name, string Type, bool Cancellation);

    private static async Task<Port> FindPortAsync(string root, string name, bool noBuild, CancellationToken ct)
    {
        var applications = Files.ProjectsOf(root, "Application");
        if (applications.Count == 0)
        {
            throw new CliException("The app has no Application project (<LeveeRole>Application</LeveeRole>), where ports are declared.");
        }
        List<Port> found = [];
        foreach (var project in applications)
        {
            var build = await CatalogCommand.BuildAsync(project, noBuild, ct);
            found.AddRange(ReadPorts(build.Target, build.Packages, project, name));
        }
        return found switch
        {
            [var port] => port,
            [] => throw new CliException($"No Application project declares a port named {name}. "
                + "Fix: name an interface in Application marked [Port], by its name or its full name (Acme.Application.IHomePrices)."),
            _ => throw new CliException($"{found.Count} ports are named {name}: {string.Join(", ", found.Select(p => $"{p.Namespace}.{p.Name}"))}. Fix: name one by its full name (--port {found[0].Namespace}.{found[0].Name})."),
        };
    }

    /// <summary>The ports named <paramref name="name"/> (simply, or in full) in the assembly <paramref name="target"/>, read from its metadata.</summary>
    internal static IReadOnlyList<Port> ReadPorts(string target, IReadOnlyList<string>? packages, string project, string name)
    {
        var graph = CatalogCommand.Graph(target, packages);
        using var context = new MetadataLoadContext(new PathAssemblyResolver([.. CatalogCommand.Frameworks(), .. graph]));
        try
        {
            var assembly = context.LoadFromAssemblyPath(Path.GetFullPath(target));
            var interfaces = Types(assembly).Where(t => t.IsInterface).ToList();
            // By its arity too: IFeed names the port IFeed, and only a generic one (IFeed<T>) when there's no other, to be refused as one.
            var named = interfaces.Where(t => t.Name == name || t.FullName == name).ToList() is { Count: > 0 } exact ? exact
                : interfaces.Where(t => t.IsGenericType && (Unticked(t.Name) == name || Unticked(t.FullName ?? "") == name)).ToList();
            return [.. named.Select(t => Read(t, context, graph, project))];
        }
        catch (FileNotFoundException e)
        {
            throw new CliException($"Can't read {name} from {Path.GetFileName(target)}: it names {e.FileName ?? "an assembly"}, which isn't where its build or restore put it. Fix: build it (dotnet build {Path.GetFileName(project)}).");
        }
    }

    private static Port Read(Type type, MetadataLoadContext context, IReadOnlyList<string> graph, string project)
    {
        if (type.IsGenericType)
        {
            throw new CliException($"{Shown(type)} is generic, and an adapter serves a port whose signatures are its own. "
                + $"Fix: declare a port of the type the vendor serves (I{Bare(Unticked(type.Name))} over it, not of T), or write this adapter by hand.");
        }
        var attribute = type.GetCustomAttributesData().FirstOrDefault(a => a.AttributeType.FullName == "Levee.PortAttribute")
            ?? throw new CliException($"{type.FullName} isn't a port: an adapter serves an interface marked [Port]. Fix: mark it [Port(SelectedBy = \"Providers:{Bare(type.Name)}\")].");
        if (!type.IsPublic && !type.IsNestedPublic)
        {
            throw new CliException($"{type.FullName} isn't public, so no Adapter project can implement it. Fix: make it public.");
        }
        var settings = attribute.NamedArguments.ToDictionary(a => a.MemberName, a => a.TypedValue.Value, StringComparer.Ordinal);
        var members = type.GetInterfaces().Prepend(type).SelectMany(i => i.GetMembers(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly)).ToList();
        if (members.FirstOrDefault(m => m is PropertyInfo or EventInfo || (m is MethodInfo { IsAbstract: true } method && (method.IsStatic || method.IsGenericMethod))) is { } unsupported)
        {
            throw new CliException($"{type.Name}.{unsupported.Name} isn't a method an adapter answers from a vendor (an instance method, not generic). "
                + "Fix: declare the port's needs as methods answering Task<Result<T>>, or write this adapter by hand.");
        }
        var methods = members.OfType<MethodInfo>().Where(m => m.IsAbstract && !m.IsSpecialName).ToList();
        if (methods.Count == 0)
        {
            throw new CliException($"{type.FullName} declares nothing for an adapter to answer.");
        }
        // Each method is an action, a record and a test, named for it without its Async: two that name one collide.
        if (methods.GroupBy(m => Snake(Verb(m.Name)), StringComparer.Ordinal).FirstOrDefault(g => g.Count() > 1) is { } collides)
        {
            throw new CliException($"{type.Name} declares {string.Join(" and ", collides.Select(m => m.Name).Distinct(StringComparer.Ordinal))}, which name one action of the vendor's ({collides.Key}). "
                + "Fix: name each method for what it asks, or write this adapter by hand.");
        }

        var names = new TypeNames(context, graph);
        var nullability = new NullabilityInfoContext();
        var read = methods.Select(m => Method(type, m, names, nullability)).ToList();
        names.Seal(type.Namespace);
        return new Port(type.Name, type.FullName!, type.Namespace ?? "", project,
            settings.GetValueOrDefault("SelectedBy") as string, settings.GetValueOrDefault("Default") as string, settings.GetValueOrDefault("Many") is true,
            [.. read.Select(r => r())], [.. names.Namespaces.Append(type.Namespace ?? "").Where(n => n.Length > 0).Distinct(StringComparer.Ordinal)],
            Scaffold.Named.Where(names.Shadowed).ToHashSet(StringComparer.Ordinal));
    }

    /// <summary>A method's shape, its types rendered once every type the port names is known, so a name two namespaces share is written in full.</summary>
    private static Func<PortMethod> Method(Type port, MethodInfo method, TypeNames names, NullabilityInfoContext nullability)
    {
        var returns = method.ReturnType;
        var task = returns.IsGenericType ? returns.GetGenericTypeDefinition().FullName : null;
        if (task is not ("System.Threading.Tasks.Task`1" or "System.Threading.Tasks.ValueTask`1")
            || returns.GetGenericArguments()[0] is not { IsGenericType: true } result
            || result.GetGenericTypeDefinition().FullName != "Levee.Result`1")
        {
            throw new CliException($"{port.Name}.{method.Name} answers {Shown(returns)}, and a vendor can fail: a port a vendor serves answers Task<Result<T>> (or ValueTask<Result<T>>), "
                + "so the vendor's failure reaches the handler as an Error. Fix: declare it so, or write this adapter by hand.");
        }
        var parameters = method.GetParameters();
        if (parameters.FirstOrDefault(p => p.ParameterType.IsByRef) is { } byRef)
        {
            throw new CliException($"{port.Name}.{method.Name} takes {byRef.Name} by reference, and a vendor's answer comes back in the Result. "
                + "Fix: take it by value and answer what it carried back in the Result<T>, or write this adapter by hand.");
        }
        var returned = nullability.Create(method.ReturnParameter);
        var returnShape = names.Shape(returns, returned, method.ReturnParameter);
        // Neither Task nor Result is a tuple, so the result's tuple names are the return's, in the same order.
        var resultShape = names.Shape(result.GetGenericArguments()[0], returned.GenericTypeArguments[0].GenericTypeArguments[0], method.ReturnParameter);
        var parameterShapes = parameters.Select(p => (p, Shape: names.Shape(p.ParameterType, nullability.Create(p), p))).ToList();
        return () => new PortMethod(method.Name, returnShape(), task.StartsWith("System.Threading.Tasks.ValueTask", StringComparison.Ordinal), resultShape(),
            [.. parameterShapes.Select(x => new PortParameter(Identifier(x.p.Name!), x.Shape(), x.p.ParameterType.FullName == "System.Threading.CancellationToken"))]);
    }

    /// <summary>
    /// Types as C# writes them, each by its simple name under a using of its namespace, unless that name is ambiguous: two
    /// types the port names share it, or a namespace the adapter imports (Levee's, System's) has one.
    /// </summary>
    private sealed class TypeNames(MetadataLoadContext context, IReadOnlyList<string> graph)
    {
        // The SDK's implicit usings: in scope in every file, so never written.
        private static readonly string[] Implicit =
            ["System", "System.Collections.Generic", "System.IO", "System.Linq", "System.Net.Http", "System.Threading", "System.Threading.Tasks"];

        // What the adapter and its test import beyond them.
        private static readonly string[] Imported =
        [
            .. Implicit, "Levee", "Levee.Http", "Levee.Generated", "Microsoft.Extensions.Configuration", "Microsoft.Extensions.DependencyInjection",
            "System.Collections.Concurrent", "System.Net", "System.Text",
        ];

        // Levee.Http isn't in an Application's build, so its public names are its own.
        private static readonly string[] Http = ["Acts", "ProviderActionAttribute", "ProviderAttribute", "ProviderClient", "ProviderOptions", "ProviderReply", "ProviderRequest"];

        private static readonly Dictionary<string, string> Keywords = new(StringComparer.Ordinal)
        {
            ["System.Boolean"] = "bool", ["System.Byte"] = "byte", ["System.SByte"] = "sbyte", ["System.Char"] = "char", ["System.Decimal"] = "decimal",
            ["System.Double"] = "double", ["System.Single"] = "float", ["System.Int16"] = "short", ["System.UInt16"] = "ushort", ["System.Int32"] = "int",
            ["System.UInt32"] = "uint", ["System.Int64"] = "long", ["System.UInt64"] = "ulong", ["System.Object"] = "object", ["System.String"] = "string",
        };

        private readonly Dictionary<string, HashSet<string>> _named = new(StringComparer.Ordinal);
        private HashSet<string>? _ambiguous;
        private ILookup<string, string>? _declared;

        public IEnumerable<string> Namespaces => _named.Values.SelectMany(n => n).Select(full => full[..full.LastIndexOf('.')]).Where(n => !Implicit.Contains(n));

        /// <summary>Walks the type now, to know every name it uses; renders it once <see cref="Seal"/> has.</summary>
        public Func<string> Shape(Type type, NullabilityInfo nullability, ParameterInfo? declared)
        {
            Walk(type);
            return () =>
            {
                var tupleNames = new Queue<string?>(declared?.GetCustomAttributesData()
                    .FirstOrDefault(a => a.AttributeType.FullName == "System.Runtime.CompilerServices.TupleElementNamesAttribute")?.ConstructorArguments[0].Value
                    is IReadOnlyCollection<CustomAttributeTypedArgument> elements ? elements.Select(e => (string?)e.Value) : []);
                return Render(type, nullability, tupleNames);
            };
        }

        /// <summary>Every name the files will see, from the namespaces they import, the port's own among them.</summary>
        public void Seal(string? port)
        {
            var namespaces = Imported.Concat(Namespaces).Append(port ?? "").ToHashSet(StringComparer.Ordinal);
            _declared = Loaded().SelectMany(Exported).Where(t => t.Namespace is { } ns && namespaces.Contains(ns)).Select(t => $"{t.Namespace}.{Simple(t.Name)}")
                .Concat(Http.Select(h => $"Levee.Http.{h}"))
                .Distinct(StringComparer.Ordinal)
                .ToLookup(full => full[(full.LastIndexOf('.') + 1)..], StringComparer.Ordinal);
            _ambiguous = [.. _named.Where(n => n.Value.Count > 1 || _declared[n.Key].Any(full => !n.Value.Contains(full))).Select(n => n.Key)];
        }

        /// <summary>Whether another type of the name is in scope where <paramref name="full"/> is written, so it's written in full (an attribute by either name).</summary>
        public bool Shadowed(string full)
        {
            var simple = full[(full.LastIndexOf('.') + 1)..];
            return new[] { simple, simple + "Attribute" }.Any(name => _declared![name].Any(other => other != full && other != full + "Attribute"));
        }

        private IEnumerable<Assembly> Loaded()
        {
            yield return context.CoreAssembly!;
            foreach (var reference in graph.Concat(["System.Runtime", "System.Net.Http", "System.Net.Primitives", "System.Linq", "System.Collections", "System.Collections.Concurrent"]))
            {
                if (Load(reference) is { } assembly)
                {
                    yield return assembly;
                }
            }
        }

        private Assembly? Load(string pathOrName)
        {
            try
            {
                return File.Exists(pathOrName) ? context.LoadFromAssemblyPath(pathOrName) : context.LoadFromAssemblyName(pathOrName);
            }
            catch (Exception e) when (e is FileNotFoundException or FileLoadException or BadImageFormatException)
            {
                return null;
            }
        }

        private static IEnumerable<Type> Exported(Assembly assembly)
        {
            try
            {
                return assembly.GetExportedTypes();
            }
            catch (Exception e) when (e is FileNotFoundException or ReflectionTypeLoadException)
            {
                return [];
            }
        }

        private void Walk(Type type)
        {
            if (type.HasElementType)
            {
                Walk(type.GetElementType()!);
                return;
            }
            if (type.IsGenericType)
            {
                foreach (var argument in type.GetGenericArguments())
                {
                    Walk(argument);
                }
            }
            if (Keywords.ContainsKey(type.FullName ?? "") || IsTuple(type) || type.FullName?.StartsWith("System.Nullable`", StringComparison.Ordinal) == true)
            {
                return;
            }
            var outer = type;
            while (outer.DeclaringType is { } declaring)
            {
                outer = declaring;
            }
            var simple = Simple(outer.Name);
            if (!_named.TryGetValue(simple, out var fulls))
            {
                _named[simple] = fulls = new(StringComparer.Ordinal);
            }
            fulls.Add($"{outer.Namespace}.{simple}");
        }

        private string Render(Type type, NullabilityInfo? nullability, Queue<string?> tupleNames)
        {
            var nullable = nullability?.ReadState == NullabilityState.Nullable && !type.IsValueType ? "?" : "";
            if (type.IsArray)
            {
                return $"{Render(type.GetElementType()!, nullability?.ElementType, tupleNames)}[{new string(',', type.GetArrayRank() - 1)}]{nullable}";
            }
            if (Keywords.TryGetValue(type.FullName ?? "", out var keyword))
            {
                return keyword + nullable;
            }
            var arguments = type.IsGenericType ? type.GetGenericArguments() : [];
            if (type.IsGenericType && type.GetGenericTypeDefinition().FullName == "System.Nullable`1")
            {
                return Render(arguments[0], nullability?.GenericTypeArguments.ElementAtOrDefault(0), tupleNames) + "?";
            }
            if (IsTuple(type))
            {
                var elementNames = arguments.Select(_ => tupleNames.TryDequeue(out var n) ? n : null).ToList();
                return "(" + string.Join(", ", arguments.Select((a, i) =>
                    Render(a, nullability?.GenericTypeArguments.ElementAtOrDefault(i), tupleNames) + (elementNames[i] is { } n ? " " + n : ""))) + ")" + nullable;
            }
            // A nested type's arguments are its outer types' first, each level taking those it adds: Dictionary<K, V>.KeyCollection.
            var levels = new List<Type>();
            for (var level = type; level is not null; level = level.DeclaringType)
            {
                levels.Insert(0, level);
            }
            var parts = new List<string>();
            var used = 0;
            foreach (var level in levels)
            {
                var count = (level.IsGenericType ? level.GetGenericArguments().Length : 0) - used;
                var simple = Simple(level.Name);
                var written = level != levels[0] ? simple : _ambiguous!.Contains(simple) ? $"global::{level.Namespace}.{simple}" : simple;
                if (count > 0)
                {
                    written += "<" + string.Join(", ", Enumerable.Range(used, count)
                        .Select(i => Render(arguments[i], nullability?.GenericTypeArguments.ElementAtOrDefault(i), tupleNames))) + ">";
                }
                parts.Add(written);
                used += count;
            }
            return string.Join(".", parts) + nullable;
        }

        private static bool IsTuple(Type type) =>
            type.IsGenericType && type.GetGenericTypeDefinition().FullName is { } definition
            && definition.StartsWith("System.ValueTuple`", StringComparison.Ordinal) && type.GetGenericArguments().Length is > 1 and < 8;

        private static string Simple(string name) => name.IndexOf('`', StringComparison.Ordinal) is var tick and >= 0 ? name[..tick] : name;
    }

    /// <summary>The files of one vendor's adapter of one port, written as the provider docs' own integration is.</summary>
    private sealed class Scaffold(string name, Port port, string adaptersNamespace, string? testsNamespace, bool billed, bool xunitImported)
    {
        private static readonly string[] AdapterUsings = ["Levee", "Levee.Http", "Microsoft.Extensions.Configuration", "Microsoft.Extensions.DependencyInjection"];

        private static readonly string[] TestUsings =
            ["System.Net", "Levee.Generated", "Levee.Testing", "Microsoft.Extensions.Configuration", "Microsoft.Extensions.DependencyInjection"];

        public string Namespace => adaptersNamespace;

        public string AdapterName { get; } = Snake(name);

        private string Api => $"{name}Api";

        public string AdapterClass => $"{name}{Bare(port.Name)}";

        public string Vendor => name;

        private string Field => char.ToLowerInvariant(name[0]) + name[1..];

        private static string Action(PortMethod method) => Snake(Verb(method));

        private static string Verb(PortMethod method) => GenerateAdapter.Verb(method.Name);

        private string Answer(PortMethod method) => $"{name}{Verb(method)}Response";

        private string Unmapped(PortMethod method) => Literal($"{name}'s answer isn't mapped into {method.Result.Replace("global::", "", StringComparison.Ordinal)} yet.");

        /// <summary>Every type the files name of Levee's, .NET's and the test's, each written in full where the port's namespaces shadow it.</summary>
        public static readonly string[] Named =
        [
            "Levee.Result", "Levee.Error", "Levee.LeveeErrors", "Levee.AdapterAttribute", "Levee.AdapterSetupAttribute", "Levee.IAdapters", "Levee.SettingsAttribute",
            "Levee.SecretAttribute",
            "Levee.Http.ProviderAttribute", "Levee.Http.ProviderActionAttribute", "Levee.Http.Acts", "Levee.Http.ProviderClient", "Levee.Http.ProviderRequest",
            "System.Threading.Tasks.Task", "System.Threading.Tasks.ValueTask", "System.Threading.CancellationToken", "System.Uri", "System.InvalidOperationException",
            "System.IAsyncDisposable", "System.Func", "System.Net.Http.DelegatingHandler", "System.Net.Http.HttpRequestMessage", "System.Net.Http.HttpResponseMessage",
            "System.Net.Http.HttpMethod", "System.Net.HttpStatusCode", "System.Collections.Generic.Dictionary", "Microsoft.Extensions.DependencyInjection.IServiceCollection",
            "Microsoft.Extensions.DependencyInjection.ServiceCollection", "Microsoft.Extensions.DependencyInjection.ServiceProvider",
            "Microsoft.Extensions.Configuration.IConfiguration", "Microsoft.Extensions.Configuration.ConfigurationBuilder", "Levee.Testing.VendorWire",
            "Levee.Testing.BilledSendRecorder",
        ];

        /// <summary>A type of <see cref="Named"/> as the files write it: by its simple name (an attribute's without its suffix), unless it's shadowed.</summary>
        private string Q(string full)
        {
            var written = full.EndsWith("Attribute", StringComparison.Ordinal) ? full[..^"Attribute".Length] : full;
            return port.Shadowed.Contains(full) ? $"global::{written}" : written[(written.LastIndexOf('.') + 1)..];
        }

        public string Adapter()
        {
            var usings = AdapterUsings
                .Concat(port.Namespaces.Where(n => n != adaptersNamespace))
                .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal);
            var text = new StringBuilder();
            foreach (var u in usings)
            {
                text.Append(CultureInfo.InvariantCulture, $"using {u};\n");
            }
            var (task, ct, result) = (Q("System.Threading.Tasks.Task"), Q("System.Threading.CancellationToken"), Q("Levee.Result"));
            text.Append(CultureInfo.InvariantCulture, $$"""

                namespace {{adaptersNamespace}};

                /// <summary>{{name}}'s API as {{name}} writes it: its records and its actions, read strictly, seen nowhere past this project.</summary>
                [{{Q("Levee.Http.ProviderAttribute")}}({{Literal(AdapterName)}})]
                internal sealed class {{Api}}({{Q("Levee.Http.ProviderClient")}}<{{Api}}> {{Field}})
                {
                """);
            text.Append('\n');
            text.Append(string.Join("\n", port.Methods.Select(m => $$"""
                    [{{Q("Levee.Http.ProviderActionAttribute")}}({{Literal(Action(m))}}, {{Q("Levee.Http.Acts")}}.Reads{{(billed ? ", Billed = true" : "")}})]
                    public {{task}}<{{result}}<{{Answer(m)}}>> {{m.Name}}({{ct}} ct) =>
                        {{Field}}.SendAsync<{{Answer(m)}}>({{Q("Levee.Http.ProviderRequest")}}.Get({{Literal(Action(m))}}), ct);

                """)));
            text.Append("}\n\n");
            foreach (var m in port.Methods)
            {
                text.Append(CultureInfo.InvariantCulture, $"internal sealed record {Answer(m)}();\n\n");
            }
            var selected = port.Selected || port.Many ? $"[{Q("Levee.AdapterAttribute")}({Literal(AdapterName)})]\n" : "";
            text.Append(CultureInfo.InvariantCulture, $$"""
                /// <summary>{{port.Name}} by {{name}}, its answers mapped into the app's own types.</summary>
                {{selected}}internal sealed class {{AdapterClass}}({{Api}} {{Field}}) : {{port.Name}}
                {
                """);
            text.Append('\n');
            text.Append(string.Join("\n", port.Methods.Select(m =>
            {
                var cancellation = m.Parameters.FirstOrDefault(p => p.Cancellation)?.Name ?? $"{ct}.None";
                return $$"""
                        public async {{m.Returns}} {{m.Name}}({{string.Join(", ", m.Parameters.Select(p => $"{p.Type} {p.Name}"))}}) =>
                            (await {{Field}}.{{m.Name}}({{cancellation}})).Bind<{{m.Result}}>(answer =>
                                {{Q("Levee.Error")}}.Unavailable({{Q("Levee.LeveeErrors")}}.NotImplemented, {{Unmapped(m)}}));

                    """;
            })));
            text.Append("}\n\n");
            var (services, configuration) = (Q("Microsoft.Extensions.DependencyInjection.IServiceCollection"), Q("Microsoft.Extensions.Configuration.IConfiguration"));
            var (request, response) = (Q("System.Net.Http.HttpRequestMessage"), Q("System.Net.Http.HttpResponseMessage"));
            // Asked for only where the port's setting chooses this adapter, so a deployment that doesn't use the vendor sets neither.
            var (chosen, where) = port.SelectedBy is { } setting && !port.Many
                ? ($", Adapter = typeof({AdapterClass})", $", needed only wherever {setting} is {AdapterName}")
                : ("", "");
            text.Append(CultureInfo.InvariantCulture, $$"""
                /// <summary>{{name}}'s address and API key, checked with every other setting as the Host starts{{where}}.</summary>
                [{{Q("Levee.SettingsAttribute")}}({{Literal(name)}}{{chosen}})]
                internal sealed partial record {{name}}Settings({{Q("System.Uri")}} Url, [property: {{Q("Levee.SecretAttribute")}}] string Key);

                internal static class {{name}}Setup
                {
                    /// <summary>
                    /// {{name}}'s typed client, registered wherever the app composes: its address and key from {{name}}Settings, and its calls'
                    /// timeouts and retries from <c>{{name}}:Calls</c>.
                    /// </summary>
                    [{{Q("Levee.AdapterSetupAttribute")}}]
                    internal static void Add{{name}}({{services}} services, {{configuration}}? configuration)
                    {
                        services.AddTransient<{{name}}Key>();
                        services.AddLeveeProvider<{{Api}}, {{name}}Settings>(settings => settings.Url, options => configuration?.GetSection("{{name}}:Calls").Bind(options))
                            .AddHttpMessageHandler<{{name}}Key>();
                    }
                }

                internal sealed class {{name}}Key({{name}}Settings settings) : {{Q("System.Net.Http.DelegatingHandler")}}
                {
                    protected override {{task}}<{{response}}> SendAsync({{request}} request, {{ct}} cancellationToken)
                    {
                        request.Headers.Authorization = new("Bearer", settings.Key);
                        return base.SendAsync(request, cancellationToken);
                    }
                }

                """);
            return Files.Lf(text.ToString());
        }

        public string Test()
        {
            var usings = TestUsings
                .Concat(port.Many || billed ? ["Levee"] : [])
                .Concat(xunitImported ? [] : ["Xunit"])
                .Concat(port.Namespaces)
                .Append(adaptersNamespace)
                .Where(n => n.Length > 0 && n != testsNamespace)
                .Distinct(StringComparer.Ordinal)
                .OrderBy(n => n.StartsWith("System", StringComparison.Ordinal) ? 0 : 1).ThenBy(n => n, StringComparer.Ordinal);
            var resolve = port.Many
                ? $"GetRequiredService<{Q("Levee.IAdapters")}<{port.Name}>>().Get({Literal(AdapterName)})"
                : $"GetRequiredService<{port.Name}>()";
            var selection = port.SelectedBy is { } setting ? $"\n            [{Literal(setting)}] = {Literal(AdapterName)}," : "";
            var (task, ct, status, provider) = (Q("System.Threading.Tasks.Task"), Q("System.Threading.CancellationToken"), Q("System.Net.HttpStatusCode"),
                Q("Microsoft.Extensions.DependencyInjection.ServiceProvider"));
            var text = new StringBuilder();
            foreach (var u in usings)
            {
                text.Append(CultureInfo.InvariantCulture, $"using {u};\n");
            }
            text.Append(CultureInfo.InvariantCulture, $$"""

                namespace {{testsNamespace}};

                /// <summary>
                /// {{port.Name}} through its {{name}} adapter, as the app composes it, over a fake of {{name}}'s wire: everything above the
                /// wire (the typed client, its retries, its reading of {{name}}'s answers, the adapter's mapping) is what runs in production.
                /// </summary>
                public sealed class {{name}}Tests : {{Q("System.IAsyncDisposable")}}
                {
                    private readonly {{provider}} _services;

                    // Each send takes the next answer queued here, in order, and is kept to assert; a send with none left is thrown.
                    private readonly {{Q("Levee.Testing.VendorWire")}} _wire;
                {{(billed ? $"\n    // What Levee recorded of each billed send: in memory, since the adapter is tested outside any operation.\n    private readonly {Q("Levee.Testing.BilledSendRecorder")} _billed;\n" : "")}}
                    public {{name}}Tests()
                    {
                        var configuration = new {{Q("Microsoft.Extensions.Configuration.ConfigurationBuilder")}}().AddInMemoryCollection(new {{Q("System.Collections.Generic.Dictionary")}}<string, string?>
                        {{{selection}}
                            ["{{name}}:Url"] = "https://{{AdapterName.Replace('_', '-')}}.test/",
                            ["{{name}}:Key"] = "key-1",
                            ["{{name}}:Calls:RetryDelay"] = "00:00:00",
                        }).Build();
                        var services = new {{Q("Microsoft.Extensions.DependencyInjection.ServiceCollection")}}().AddLogging().AddLeveeOperations(configuration);
                        _wire = services.AddLeveeVendorWire({{Literal(AdapterName)}});{{(billed ? "\n        _billed = services.AddLeveeBilledSendRecorder();" : "")}}
                        _services = services.BuildServiceProvider();
                    }

                    private static {{ct}} Ct => TestContext.Current.CancellationToken;

                    public {{Q("System.Threading.Tasks.ValueTask")}} DisposeAsync() => _services.DisposeAsync();

                    private async {{task}}<T> AskAsync<T>({{Q("System.Func")}}<{{port.Name}}, {{task}}<T>> ask)
                    {
                        await using var scope = _services.CreateAsyncScope();
                        return await ask(scope.ServiceProvider.{{resolve}});
                    }

                    private static T Unwritten<T>(string what) => throw new {{Q("System.InvalidOperationException")}}($"Write {what}.");

                """);
            text.Append('\n');
            text.Append(string.Join("\n", port.Methods.Select(m =>
            {
                var arguments = string.Join(", ", m.Parameters.Select(p => p.Cancellation ? "Ct" : "default!"));
                return $$"""
                        [Fact]
                        public async {{task}} {{Verb(m)}}_answers_what_{{name}}_answered()
                        {
                            // The answer as {{name}}'s documentation shows it, for the arguments below, and what it means in the app's own type:
                            // red until both are written and the adapter maps the one to the other.
                            _wire.AnswersJson({{status}}.OK, "{}");
                            {{m.Result}} expected = Unwritten<{{m.Result}}>({{Literal($"the {m.Result.Replace("global::", "", StringComparison.Ordinal)} {name}'s answer above means")}});

                            var answered = await AskAsync(port => port.{{m.Name}}({{arguments}}){{(m.ValueTask ? ".AsTask()" : "")}});

                            Assert.True(answered.IsSuccess, answered.Error?.Message);
                            Assert.Equal(expected, answered.Value);
                            var sent = Assert.Single(_wire.Sent);
                            Assert.Equal(({{Q("System.Net.Http.HttpMethod")}}.Get, {{Literal(Action(m))}}), (sent.Method, sent.Path));
                            Assert.True(sent.Carries("Authorization", "Bearer key-1"));{{(billed ? "\n            Assert.Equal(BilledOutcome.Answered, Assert.Single(_billed.Sends).Outcome);" : "")}}
                        }

                    """;
            })));
            text.Append("}\n");
            return Files.Lf(text.ToString());
        }

        public IEnumerable<string> Left(string file, bool tested)
        {
            yield return $"{Api} ({file}): each action's request (its method, path and query) and its answer's members, as {name} documents them, "
                + "and Naming if they aren't camelCase; an answer it documents beyond 2xx (a 404, a refusal) is read with SendAsync's reply overload.";
            foreach (var m in port.Methods)
            {
                yield return $"{AdapterClass}.{m.Name}: what {port.Name}'s arguments send {name}, and its answer mapped into {m.Result}; "
                    + $"an answer {m.Result} can't hold is {name} breaking its contract (Error.Conflict(LeveeErrors.ProviderUnexpectedResponse, ...)).";
            }
            yield return $"{name}Key: how {name} authenticates, if not with a bearer key.";
            yield return $"{name}:Url and {name}:Key, {(port.SelectedBy is { } s && !port.Many ? $"wherever {s} is {AdapterName}" : "in each deployment")}: the key in the environment "
                + $"({name}__Key) or the secret store the configuration reads, in Development with dotnet user-secrets, never a committed appsettings file (LEVEE037); "
                + $"{name}:Calls tunes its timeouts and retries.";
            if (!billed)
            {
                yield return $"Whether {name} bills each call: if it does, Billed = true on its actions (--billed writes it).";
            }
            if (tested)
            {
                yield return $"{name}Tests: the arguments each asks with, {name}'s answer to them, and the value that answer means (expected); each is red until both are written and the mapping makes the one the other.";
            }
        }
    }

    /// <summary>
    /// The project of <paramref name="role"/> the scaffold goes in: the one at the path named, else the one of the name, else
    /// the app's one, and otherwise each named so the caller can say.
    /// </summary>
    private static string Destination(string root, string workingDirectory, string role, string? named, string option, string what)
    {
        var projects = Files.ProjectsOf(root, role);
        if (named is not null)
        {
            var path = Path.GetFullPath(named, workingDirectory).TrimEnd(Path.DirectorySeparatorChar);
            if (projects.Where(p => p == path || Path.GetDirectoryName(p) == path).ToList() is [var exact])
            {
                return exact;
            }
            return projects.Where(p => Path.GetFileNameWithoutExtension(p) == named || Path.GetFileName(p) == named).ToList() switch
            {
                [var one] => one,
                [] => throw new CliException($"{named} isn't one of the app's {role} projects: {string.Join(", ", projects.Select(p => Path.GetRelativePath(root, p)))}."),
                var several => throw new CliException($"{several.Count} {role} projects are named {named}: {string.Join(", ", several.Select(p => Path.GetRelativePath(root, p)))}. "
                    + $"Fix: name one by its path ({option} {Path.GetRelativePath(workingDirectory, Path.GetDirectoryName(several[0])!)}); nothing was written."),
            };
        }
        return projects switch
        {
            [var only] => only,
            [] => throw new CliException($"The app has no {role} project (<LeveeRole>{role}</LeveeRole>) for {what}."),
            _ => throw new CliException($"Which is {what}? The app has {projects.Count} {role} projects: {string.Join(", ", projects.Select(p => Path.GetRelativePath(root, p)))}. "
                + $"Fix: name it ({option} {Path.GetFileNameWithoutExtension(projects[0])}); nothing was written."),
        };
    }

    /// <summary>A type of an Adapter project's build that implements the port, by the interfaces it implements, and the name it's given.</summary>
    private sealed record Serving(string Project, string Type, string? Name);

    /// <summary>What serves the port in every Adapter project, read from their builds: the port's own full name, whatever a source spells.</summary>
    private static async Task<List<Serving>> ServingAsync(string root, Port port, bool noBuild, CancellationToken ct)
    {
        List<Serving> found = [];
        foreach (var project in Files.ProjectsOf(root, "Adapter"))
        {
            var build = await CatalogCommand.BuildAsync(project, noBuild, ct);
            var graph = CatalogCommand.Graph(build.Target, build.Packages);
            using var context = new MetadataLoadContext(new PathAssemblyResolver([.. CatalogCommand.Frameworks(), .. graph]));
            try
            {
                found.AddRange(Types(context.LoadFromAssemblyPath(Path.GetFullPath(build.Target)))
                    .Where(t => t is { IsClass: true, IsAbstract: false } && t.GetInterfaces().Any(i => i.FullName == port.FullName))
                    .Select(t => new Serving(project, t.FullName!, t.GetCustomAttributesData().FirstOrDefault(a => a.AttributeType.FullName == "Levee.AdapterAttribute")
                        ?.ConstructorArguments.FirstOrDefault().Value as string)));
            }
            catch (FileNotFoundException e)
            {
                throw new CliException($"Can't read {Path.GetFileName(project)}'s build: it names {e.FileName ?? "an assembly"}, which isn't where its build or restore put it. Fix: build it (dotnet build {Path.GetFileName(project)}).");
            }
        }
        return found;
    }

    /// <summary>
    /// A file a run of this would write, already there, is this vendor's adapter of this port, as its build says (a rerun
    /// keeps it); anything else of the name is refused, never taken for the scaffold's own.
    /// </summary>
    private static void Theirs(string root, string adapterFile, string? testFile, Scaffold scaffold, Port port, bool built)
    {
        if (File.Exists(adapterFile) && !built)
        {
            throw new CliException($"{Relative(root, adapterFile)} is there, and its project's build has no {scaffold.AdapterClass} serving {port.FullName}: it's another port's, "
                + $"or isn't built. Fix: build it, add {port.Name}'s adapter to it by hand, or scaffold the vendor under another name; nothing was written.");
        }
        if (testFile is not null && File.Exists(testFile) && !File.Exists(adapterFile))
        {
            throw new CliException($"{Relative(root, testFile)} is there, and the adapter it would test isn't. Fix: move it aside, or scaffold the vendor under another name; nothing was written.");
        }
    }

    /// <summary>The port's other adapters, as their builds have them: what the new one must sit beside.</summary>
    private static void Competing(List<Serving> others, Scaffold scaffold, Port port)
    {
        if (!port.Selected && !port.Many && others is [var existing, ..])
        {
            throw new CliException($"{port.Name} has exactly one adapter, {Simple(existing.Type)}, since it names no setting to choose among them. "
                + $"Fix: declare it [Port(SelectedBy = \"Providers:{Bare(port.Name)}\")] and name each adapter [Adapter(\"name\")], then run this again.");
        }
        if (port.Many && others.FirstOrDefault(o => o.Name is null) is { } unnamed)
        {
            throw new CliException($"{port.Name}'s set has an unnamed adapter, {Simple(unnamed.Type)}, and a set names every adapter or none (LEVEE108). "
                + $"Fix: name each of its adapters [Adapter(\"name\")], then run this again.");
        }
        if (others.FirstOrDefault(o => o.Name == scaffold.AdapterName) is { } same)
        {
            throw new CliException($"{Simple(same.Type)} is {port.Name}'s adapter named {scaffold.AdapterName} already. Fix: scaffold the vendor under another name.");
        }

        static string Simple(string full) => full[(full.LastIndexOfAny(['.', '+']) + 1)..];
    }

    /// <summary>
    /// Whether the Test project imports Xunit for every file; it must reference xunit.v3 itself, whose TestContext and
    /// runner the test is written for, or it's named before anything is written.
    /// </summary>
    private static async Task<bool> XunitAsync(string tests, CancellationToken ct)
    {
        var stdout = (await Child.RunAsync(Child.Dotnet(["msbuild", tests, "-getItem:PackageReference", "-getItem:Using", "-nologo", .. Child.NoNodeReuse]),
            Child.Evaluate, ct)).Output;
        List<string> Items(JsonElement items, string kind) => items.TryGetProperty(kind, out var list)
            ? [.. list.EnumerateArray().Select(r => r.GetProperty("Identity").GetString() ?? "")]
            : [];
        var (packages, usings) = (new List<string>(), new List<string>());
        try
        {
            using var json = JsonDocument.Parse(stdout[Math.Max(0, stdout.IndexOf('{', StringComparison.Ordinal))..]);
            if (json.RootElement.TryGetProperty("Items", out var items))
            {
                (packages, usings) = (Items(items, "PackageReference"), Items(items, "Using"));
            }
        }
        catch (JsonException)
        {
            // Not what MSBuild reports for an evaluated project: what it references isn't known, and is named below.
        }
        if (!packages.Any(p => p.Equals("xunit.v3", StringComparison.OrdinalIgnoreCase)))
        {
            throw new CliException($"{Path.GetFileName(tests)} isn't on xUnit v3 (it references no xunit.v3), which the adapter's test is written for. "
                + "Fix: name a Test project that is (--tests), or reference xunit.v3 in it; nothing was written.");
        }
        return usings.Contains("Xunit", StringComparer.Ordinal);
    }

    private static bool Source(string path) =>
        !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
        && !path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal);

    /// <summary>Whether the project's text references <paramref name="referenced"/>, by its file's name however the path's written.</summary>
    private static bool References(string text, string referenced) =>
        ProjectReference().Matches(text).Any(m => Path.GetFileName(m.Groups[1].Value.Replace('\\', '/')) == Path.GetFileName(referenced));

    private static bool ReferencesHttp(string text) => HttpReference().IsMatch(text);

    private static bool ReferencesTesting(string text) => TestingReference().IsMatch(text);

    private static string Relative(string from, string to) => Path.GetRelativePath(from, to).Replace(Path.DirectorySeparatorChar, '/');

    /// <summary>The Directory.Packages.props the project's versions come from, if they're central.</summary>
    internal static string? Central(string project, string root)
    {
        for (var dir = new DirectoryInfo(Path.GetDirectoryName(project)!); dir is not null; dir = dir.Parent)
        {
            if (Path.Combine(dir.FullName, "Directory.Packages.props") is var props && File.Exists(props))
            {
                return props;
            }
            if (dir.FullName == root)
            {
                break;
            }
        }
        return null;
    }

    /// <summary>One of Levee's packages at Levee's own version: the packages move together.</summary>
    internal static string AddPackageVersion(string text, string package)
    {
        if (text.Contains($"""<PackageVersion Include="{package}" """, StringComparison.Ordinal))
        {
            return text;
        }
        if (LeveePackageVersion().Match(text) is not { Success: true } levee)
        {
            return AddItem(text, "PackageVersion", $"""<PackageVersion Include="{package}" Version="{Cli.Version}" />""");
        }
        // Among the Levee packages listed right after Levee's own, in order, so two a run adds read as one list.
        var at = levee.Index + levee.Length;
        while (LeveePackageVersionAt().Match(text, at) is { Success: true } next && next.Index == at && string.CompareOrdinal(next.Groups["package"].Value, package) < 0)
        {
            at += next.Length;
        }
        return text.Insert(at, $"{levee.Groups["indent"].Value}<PackageVersion Include=\"{package}\" Version=\"{levee.Groups["version"].Value}\" />\n");
    }

    internal static string LeveeVersion(string csproj) => LeveePackageReference().Match(csproj) is { Success: true } m ? m.Groups[1].Value : Cli.Version;

    /// <summary>The item added after the last of its kind, or in an item group of its own.</summary>
    internal static string AddItem(string text, string kind, string item)
    {
        var existing = ItemLine(kind).Matches(text);
        if (existing.Count > 0)
        {
            var last = existing[^1];
            return text.Insert(last.Index + last.Length, $"{last.Groups["indent"].Value}{item}\n");
        }
        var end = text.LastIndexOf("</Project>", StringComparison.Ordinal);
        return end < 0 ? text : text.Insert(end, $"  <ItemGroup>\n    {item}\n  </ItemGroup>\n");
    }

    private sealed record Selection(Func<string, string>? Edit, string? Note);

    private static readonly JsonSerializerOptions Settings = new() { WriteIndented = true, IndentSize = 2, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>
    /// The port's setting, naming the new adapter, in the one Host's settings: only where it's unset and the port has no
    /// default, since the Host doesn't start without it then, and only by adding it where nothing of it is: no key on its
    /// path, as configuration reads keys (nested or written flat with colons, in any case). A file that isn't UTF-8 JSON
    /// written as .NET writes it is the deployment's, left as it is.
    /// </summary>
    private static Selection Select(string settings, string setting, string adapter, string? fallback, string file)
    {
        var manual = $"{setting} chooses the adapter: set it to {adapter} in {file}";
        if (Plan.Utf8(settings) is not { } text || Parse(text) is not { } document || document.ToJsonString(Settings) + "\n" != text)
        {
            return new(null, $"{manual} ({file} is written in a way this doesn't rewrite).");
        }
        // Anything at the setting or under it, or a value where a section on its path would be: a section it's added into isn't.
        var on = Keys(document, "").Where(k => string.Equals(k.Key, setting, StringComparison.OrdinalIgnoreCase)
            || k.Key.StartsWith(setting + ":", StringComparison.OrdinalIgnoreCase)
            || (setting.StartsWith(k.Key + ":", StringComparison.OrdinalIgnoreCase) && k.Value is not JsonObject)).ToList();
        if (on is [{ Value: JsonValue value } only] && string.Equals(only.Key, setting, StringComparison.OrdinalIgnoreCase) && value.TryGetValue<string>(out var chosen))
        {
            return string.Equals(chosen.Trim(), adapter, StringComparison.Ordinal) ? new(null, null)
                : new(null, $"{setting} chooses '{chosen}' in {file}: set it to {adapter} where {adapter} is to serve.");
        }
        if (on.Count > 0)
        {
            return new(null, $"{manual}: {string.Join(", ", on.Select(k => k.Key))} is there already, so it's left as it is.");
        }
        if (fallback is not null)
        {
            return new(null, $"{setting} is unset, so {fallback} serves: set it to {adapter} where {adapter} is to.");
        }
        var path = setting.Split(':');
        JsonObject section = document;
        foreach (var key in path[..^1])
        {
            var found = section.Where(p => string.Equals(p.Key, key, StringComparison.OrdinalIgnoreCase)).ToList();
            if (found.Count > 1 || found is [{ Value: not JsonObject }])
            {
                return new(null, $"{manual}: it names {key} more than one way, so it's left as it is.");
            }
            if (found is not [{ Value: JsonObject inner }])
            {
                break;
            }
            section = inner;
        }
        return new(Choose(path, adapter), null);

        static JsonObject? Parse(string text)
        {
            try
            {
                return JsonNode.Parse(text) as JsonObject;
            }
            catch (Exception e) when (e is JsonException or ArgumentException or InvalidOperationException)
            {
                return null;
            }
        }

        // Every key configuration reads from the file, and the node it reads it from: a section, a value, a list's item.
        static IEnumerable<(string Key, JsonNode? Value)> Keys(JsonNode? node, string prefix)
        {
            var children = node switch
            {
                JsonObject o => o.Select(p => (p.Key, p.Value)),
                JsonArray a => a.Select((v, i) => (i.ToString(CultureInfo.InvariantCulture), v)),
                _ => [],
            };
            foreach (var (key, child) in children)
            {
                var full = prefix.Length == 0 ? key : $"{prefix}:{key}";
                yield return (full, child);
                foreach (var nested in Keys(child, full))
                {
                    yield return nested;
                }
            }
        }

        // Each section on the path as the file already names it, the setting added under the last that's there.
        static Func<string, string> Choose(string[] path, string adapter) => text =>
        {
            var document = Parse(text) ?? throw new CliException("The settings changed since this read them; nothing was written. Fix: run it again.");
            var section = document;
            foreach (var key in path[..^1])
            {
                if (section.FirstOrDefault(p => string.Equals(p.Key, key, StringComparison.OrdinalIgnoreCase)).Value is JsonObject inner)
                {
                    section = inner;
                    continue;
                }
                JsonObject added = [];
                section[key] = added;
                section = added;
            }
            section[path[^1]] = adapter;
            return document.ToJsonString(Settings) + "\n";
        };
    }

    /// <summary>
    /// What the command would change: each file it creates, unless one is there (kept, whatever it holds), and each it
    /// edits, by insertions alone, read as LF and written back with the line breaks and byte-order mark it had. A file that
    /// isn't UTF-8 is refused. Each file is written only if it's still as it was read, checked as it's written, under a lock.
    /// </summary>
    internal sealed class Plan(string root)
    {
        private sealed record Read(byte[]? Raw, string? Before, string After);

        private static readonly UTF8Encoding Strict = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

        private static readonly byte[] Bom = [0xEF, 0xBB, 0xBF];

        private readonly Dictionary<string, Read> _changes = new(StringComparer.Ordinal);

        public List<string> Kept { get; } = [];

        public IReadOnlyList<(string Path, string? Before, string After)> Changes =>
            [.. _changes.Where(c => c.Value.Before != c.Value.After).Select(c => (c.Key, c.Value.Before, c.Value.After))];

        public void Create(string path, string content)
        {
            if (File.Exists(path))
            {
                if (Utf8(path) is not { } there || Files.Lf(there) != content)
                {
                    Kept.Add(path);
                }
                return;
            }
            _changes[path] = new(null, null, content);
        }

        public void Edit(string path, Func<string, string> edit)
        {
            if (!_changes.TryGetValue(path, out var planned))
            {
                var raw = File.ReadAllBytes(path);
                var text = Decode(raw) ?? throw new CliException($"{Display(path)} isn't UTF-8, which this edits alone; nothing was written. Fix: save it as UTF-8, or make its change by hand.");
                planned = new(raw, Files.Lf(text), Files.Lf(text));
            }
            _changes[path] = planned with { After = edit(planned.After) };
        }

        public string Display(string path) => Relative(root, path);

        /// <summary>Called as each file is about to be written: what a test changes there, between the check and the write.</summary>
        internal Action<string>? Writing { get; init; }

        public void Write()
        {
            var changes = _changes.Where(c => c.Value.Before != c.Value.After).ToList();
            foreach (var (path, read) in changes)
            {
                try
                {
                    if (read.Raw is null ? File.Exists(path) : !File.Exists(path) || !File.ReadAllBytes(path).AsSpan().SequenceEqual(read.Raw))
                    {
                        throw new IOException("changed");
                    }
                }
                catch (IOException)
                {
                    throw new CliException($"{Display(path)} changed since this read it; nothing was written. Fix: run it again.");
                }
            }
            List<string> written = [];
            foreach (var (path, read) in changes)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                Writing?.Invoke(path);
                try
                {
                    // Held from the check to the write, so nothing written between them is written over.
                    using var file = new FileStream(path, read.Raw is null ? FileMode.CreateNew : FileMode.Open, FileAccess.ReadWrite, FileShare.None);
                    if (read.Raw is not null)
                    {
                        using var current = new MemoryStream();
                        file.CopyTo(current);
                        if (!current.ToArray().AsSpan().SequenceEqual(read.Raw))
                        {
                            throw new IOException("changed");
                        }
                        file.SetLength(0);
                    }
                    file.Write(Encode(read));
                    written.Add(Display(path));
                }
                catch (IOException)
                {
                    throw new CliException($"{Display(path)} changed as this wrote it, so it wasn't written{(written.Count == 0 ? ", nor anything else" : $"; {string.Join(", ", written)} was")}. Fix: look at it, then run it again.");
                }
            }
        }

        /// <summary>The file's text if it's UTF-8 (a byte-order mark aside), or null.</summary>
        public static string? Utf8(string path) => Decode(File.ReadAllBytes(path));

        private static string? Decode(byte[] raw)
        {
            try
            {
                var text = Strict.GetString(raw.AsSpan().StartsWith(Bom) ? raw[Bom.Length..] : raw);
                // UTF-16 without its mark decodes as UTF-8 with a NUL beside each character.
                return text.Contains('\0', StringComparison.Ordinal) ? null : text;
            }
            catch (DecoderFallbackException)
            {
                return null;
            }
        }

        private static byte[] Encode(Read read)
        {
            var crlf = read.Raw is not null && Decode(read.Raw)!.Contains("\r\n", StringComparison.Ordinal);
            var text = Strict.GetBytes(crlf ? read.After.Replace("\n", "\r\n", StringComparison.Ordinal) : read.After);
            return read.Raw is not null && read.Raw.AsSpan().StartsWith(Bom) ? [.. Bom, .. text] : text;
        }
    }

    /// <summary>The change as a unified diff, three lines of context around each hunk.</summary>
    internal static IEnumerable<string> UnifiedDiff(string path, string? before, string after)
    {
        string[] Lines(string? text) => text is null or "" ? [] : text.TrimEnd('\n').Split('\n');
        var (a, b) = (Lines(before), Lines(after));
        yield return before is null ? "--- /dev/null" : $"--- a/{path}";
        yield return $"+++ b/{path}";
        var lcs = new int[a.Length + 1, b.Length + 1];
        for (var i = a.Length - 1; i >= 0; i--)
        {
            for (var j = b.Length - 1; j >= 0; j--)
            {
                lcs[i, j] = a[i] == b[j] ? lcs[i + 1, j + 1] + 1 : Math.Max(lcs[i + 1, j], lcs[i, j + 1]);
            }
        }
        var script = new List<(char Op, string Line, int A, int B)>();
        for (int i = 0, j = 0; i < a.Length || j < b.Length;)
        {
            if (i < a.Length && j < b.Length && a[i] == b[j])
            {
                script.Add((' ', a[i], i++, j++));
            }
            else if (i < a.Length && (j == b.Length || lcs[i + 1, j] >= lcs[i, j + 1]))
            {
                script.Add(('-', a[i], i++, j));
            }
            else
            {
                script.Add(('+', b[j], i, j++));
            }
        }
        const int Context = 3;
        for (var k = 0; k < script.Count;)
        {
            if (script[k].Op == ' ')
            {
                k++;
                continue;
            }
            var start = Math.Max(0, k - Context);
            var end = k;
            for (var last = k; end < script.Count; end++)
            {
                if (script[end].Op != ' ')
                {
                    last = end;
                }
                else if (end - last > Context * 2)
                {
                    end = last + Context + 1;
                    break;
                }
            }
            end = Math.Min(end, script.Count);
            var hunk = script.GetRange(start, end - start);
            var removed = hunk.Count(h => h.Op != '+');
            var added = hunk.Count(h => h.Op != '-');
            yield return $"@@ -{(removed == 0 ? hunk[0].A : hunk[0].A + 1)},{removed} +{(added == 0 ? hunk[0].B : hunk[0].B + 1)},{added} @@";
            foreach (var h in hunk)
            {
                yield return $"{h.Op}{h.Line}";
            }
            k = end;
        }
    }

    private static IEnumerable<Type> Types(Assembly assembly)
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

    /// <summary>A method's name as its action's: FindAsync is Find.</summary>
    private static string Verb(string method) => method.EndsWith("Async", StringComparison.Ordinal) && method.Length > "Async".Length ? method[..^"Async".Length] : method;

    private static string Unticked(string name) => name.IndexOf('`', StringComparison.Ordinal) is var tick and >= 0 ? name[..tick] : name;

    /// <summary>A type as a message names it: <c>Task&lt;int&gt;</c>.</summary>
    private static string Shown(Type type) => type.IsGenericType
        ? $"{Unticked(type.Name)}<{string.Join(", ", type.GetGenericArguments().Select(Shown))}>"
        : type.Name;

    /// <summary>A port's name without its interface's I: IHomePrices is HomePrices.</summary>
    private static string Bare(string port) => port.Length > 1 && port[0] == 'I' && char.IsUpper(port[1]) ? port[1..] : port;

    /// <summary>AcmePrices is acme_prices: a provider's and an adapter's name, as operations are named.</summary>
    private static string Snake(string pascal) =>
        string.Concat(pascal.Select((c, i) => char.IsUpper(c) ? (i > 0 && !char.IsUpper(pascal[i - 1]) ? "_" : "") + char.ToLowerInvariant(c) : c.ToString()));

    private static string Identifier(string name) => Reserved.Contains(name) ? "@" + name : name;

    private static readonly HashSet<string> Reserved = new(StringComparer.Ordinal)
    {
        "abstract", "as", "base", "bool", "break", "byte", "case", "catch", "char", "checked", "class", "const", "continue", "decimal", "default",
        "delegate", "do", "double", "else", "enum", "event", "explicit", "extern", "false", "finally", "fixed", "float", "for", "foreach", "goto", "if",
        "implicit", "in", "int", "interface", "internal", "is", "lock", "long", "namespace", "new", "null", "object", "operator", "out", "override",
        "params", "private", "protected", "public", "readonly", "ref", "return", "sbyte", "sealed", "short", "sizeof", "stackalloc", "static", "string",
        "struct", "switch", "this", "throw", "true", "try", "typeof", "uint", "ulong", "unchecked", "unsafe", "ushort", "using", "virtual", "void",
        "volatile", "while",
    };

    private static string Literal(string value) =>
        "\"" + value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal) + "\"";

    [GeneratedRegex("^[A-Z][A-Za-z0-9]*$")]
    private static partial Regex TypeName();

    [GeneratedRegex("""<ProjectReference\s+Include="([^"]+)"[^>]*>""")]
    private static partial Regex ProjectReference();

    [GeneratedRegex("""<(?:PackageReference|ProjectReference)\b[^>]*?\sInclude="(?:[^"]*[/\\])?Levee\.Http(?:\.csproj)?"[^>]*>""")]
    private static partial Regex HttpReference();

    [GeneratedRegex("""<(?:PackageReference|ProjectReference)\b[^>]*?\sInclude="(?:[^"]*[/\\])?Levee\.Testing(?:\.csproj)?"[^>]*>""")]
    private static partial Regex TestingReference();

    [GeneratedRegex("""^(?<indent>[ \t]*)<PackageVersion\s+Include="Levee"\s+Version="(?<version>[^"]+)"\s*/>[ \t]*\n""", RegexOptions.Multiline)]
    private static partial Regex LeveePackageVersion();

    [GeneratedRegex("""\G[ \t]*<PackageVersion\s+Include="(?<package>Levee\.[^"]+)"[^>]*/>[ \t]*\r?\n""")]
    private static partial Regex LeveePackageVersionAt();

    [GeneratedRegex("""<PackageReference\s+Include="Levee"\s+Version="([^"]+)"[^>]*>""")]
    private static partial Regex LeveePackageReference();

    private static Regex ItemLine(string kind) => new($"""^(?<indent>[ \t]*)<{kind}\s[^\n]*/>[ \t]*\n""", RegexOptions.Multiline, TimeSpan.FromSeconds(1));

}
