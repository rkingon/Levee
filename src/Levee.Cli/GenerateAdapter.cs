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

    public static async Task WriteAsync(Args args, string workingDirectory, TextWriter output)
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
        var port = await FindPortAsync(root, portName, args.Flag("no-build"));
        var adapters = Destination(root, workingDirectory, "Adapter", args.Option("project"), "--project", "the Adapter project it's written in");
        if (!port.Selected && !port.Many && Implementations(root, adapters, port) is [var existing, ..])
        {
            throw new CliException($"{port.Name} has exactly one adapter, {existing}, since it names no setting to choose among them. "
                + $"Fix: declare it [Port(SelectedBy = \"Providers:{Bare(port.Name)}\")] and name each adapter [Adapter(\"name\")], then run this again.");
        }
        if (!References(File.ReadAllText(adapters), port.Project))
        {
            throw new CliException($"{Path.GetFileName(adapters)} doesn't reference {Path.GetFileName(port.Project)}, which declares {port.Name}. "
                + $"Fix: add <ProjectReference Include=\"{Relative(Path.GetDirectoryName(adapters)!, port.Project)}\" /> to it, or name the Adapter project that does (--project).");
        }
        var tests = Files.ProjectsOf(root, "Test") is { Count: 0 } && args.Option("tests") is null
            ? null
            : Destination(root, workingDirectory, "Test", args.Option("tests"), "--tests", "the Test project its test is written in");
        var composition = Files.ProjectsOf(root, "Composition").Count > 0
            ? Destination(root, workingDirectory, "Composition", args.Option("composition"), "--composition", "the composition root that registers it")
            : Files.ProjectsOf(root, "Host").Count > 0 ? Destination(root, workingDirectory, "Host", args.Option("composition"), "--composition", "the composition root that registers it") : null;
        var hosts = Files.ProjectsOf(root, "Host");

        var scaffold = new Scaffold(name, port, Files.RootNamespace(adapters), tests is null ? null : Files.RootNamespace(tests), args.Flag("billed"));
        var plan = new Plan(root);
        plan.Create(Path.Combine(Path.GetDirectoryName(adapters)!, $"{name}.cs"), scaffold.Adapter());
        if (!ReferencesHttp(File.ReadAllText(adapters)))
        {
            plan.Edit(adapters, text => AddItem(text, "PackageReference", Central(adapters, root) is null
                ? $"""<PackageReference Include="Levee.Http" Version="{LeveeVersion(text)}" />"""
                : """<PackageReference Include="Levee.Http" />"""));
            if (Central(adapters, root) is { } packages)
            {
                plan.Edit(packages, AddPackageVersion);
            }
        }
        if (tests is not null)
        {
            plan.Create(Path.Combine(Path.GetDirectoryName(tests)!, $"{name}Tests.cs"), scaffold.Test());
            plan.Edit(tests, text => References(text, adapters) ? text
                : AddItem(text, "ProjectReference", $"""<ProjectReference Include="{Relative(Path.GetDirectoryName(tests)!, adapters)}" />"""));
        }
        List<string> left = [];
        if (composition is not null)
        {
            plan.Edit(composition, text => References(text, adapters) ? text
                : AddItem(text, "ProjectReference", $"""<ProjectReference Include="{Relative(Path.GetDirectoryName(composition)!, adapters)}" />"""));
            if (Registration(composition, name, scaffold.Namespace) is { } registration)
            {
                plan.Edit(registration.Path, registration.Edit);
            }
            else
            {
                left.Add($"Register it where {Path.GetFileNameWithoutExtension(composition)} composes, beside AddLeveeOperations: services.Add{name}(configuration) (using {scaffold.Namespace}).");
            }
        }
        else
        {
            left.Add($"Register it where the app composes, beside AddLeveeOperations: services.Add{name}(configuration) (using {scaffold.Namespace}).");
        }
        if (port.SelectedBy is { } setting)
        {
            var selection = hosts is [var host] && Path.Combine(Path.GetDirectoryName(host)!, "appsettings.json") is var settings && File.Exists(settings)
                ? Select(settings, setting, scaffold.AdapterName, port.Default)
                : new Selection(null, $"{setting} chooses {port.Name}'s adapter: set it to {scaffold.AdapterName} in each Host's configuration that uses {name}.");
            if (selection.Edit is not null)
            {
                plan.Edit(Path.Combine(Path.GetDirectoryName(hosts[0])!, "appsettings.json"), selection.Edit);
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
        foreach (var change in plan.Changes)
        {
            if (write)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(change.Path)!);
                await File.WriteAllTextAsync(change.Path, change.After);
            }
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
        foreach (var line in left.Concat(scaffold.Left(plan.Display(Path.Combine(Path.GetDirectoryName(adapters)!, $"{name}.cs")), tests is not null)))
        {
            await output.WriteLineAsync($"  - {line}");
        }
    }

    /// <summary>The port as its build declares it, every method the adapter implements with its C# signature.</summary>
    internal sealed record Port(string Name, string Namespace, string Project, string? SelectedBy, string? Default, bool Many,
        IReadOnlyList<PortMethod> Methods, IReadOnlyList<string> Namespaces, IReadOnlySet<string> Shadowed)
    {
        public bool Selected => SelectedBy is not null;
    }

    /// <param name="Returns">As C# writes it: <c>Task&lt;Result&lt;HomePrice&gt;&gt;</c>.</param>
    /// <param name="Result">What its <c>Result</c> carries: <c>HomePrice</c>.</param>
    internal sealed record PortMethod(string Name, string Returns, bool ValueTask, string Result, IReadOnlyList<PortParameter> Parameters);

    internal sealed record PortParameter(string Name, string Type, bool Cancellation);

    private static async Task<Port> FindPortAsync(string root, string name, bool noBuild)
    {
        var applications = Files.ProjectsOf(root, "Application");
        if (applications.Count == 0)
        {
            throw new CliException("The app has no Application project (<LeveeRole>Application</LeveeRole>), where ports are declared.");
        }
        List<Port> found = [];
        foreach (var project in applications)
        {
            var build = await CatalogCommand.BuildAsync(project, noBuild);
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
            var named = Types(assembly).Where(t => t.IsInterface && (t.Name == name || t.FullName == name)).ToList();
            return [.. named.Select(t => Read(t, context, graph, project))];
        }
        catch (FileNotFoundException e)
        {
            throw new CliException($"Can't read {name} from {Path.GetFileName(target)}: it names {e.FileName ?? "an assembly"}, which isn't where its build or restore put it. Fix: build it (dotnet build {Path.GetFileName(project)}).");
        }
    }

    private static Port Read(Type type, MetadataLoadContext context, IReadOnlyList<string> graph, string project)
    {
        var attribute = type.GetCustomAttributesData().FirstOrDefault(a => a.AttributeType.FullName == "Levee.PortAttribute")
            ?? throw new CliException($"{type.FullName} isn't a port: an adapter serves an interface marked [Port]. Fix: mark it [Port(SelectedBy = \"Providers:{Bare(type.Name)}\")].");
        if (!type.IsPublic && !type.IsNestedPublic)
        {
            throw new CliException($"{type.FullName} isn't public, so no Adapter project can implement it. Fix: make it public.");
        }
        if (type.IsGenericType)
        {
            throw new CliException($"{type.FullName} is generic: Levee scaffolds an adapter of a port whose signatures are its own.");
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
        if (methods.GroupBy(m => m.Name, StringComparer.Ordinal).FirstOrDefault(g => g.Count() > 1) is { } overloaded)
        {
            throw new CliException($"{type.Name} declares {overloaded.Key} {overloaded.Count()} times, and each is an action of the vendor's with a name of its own. Fix: name each for what it asks.");
        }

        var names = new TypeNames(context, graph);
        var nullability = new NullabilityInfoContext();
        var read = methods.Select(m => Method(type, m, names, nullability)).ToList();
        names.Seal(type.Namespace);
        return new Port(type.Name, type.Namespace ?? "", project,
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
            throw new CliException($"{port.Name}.{method.Name} takes {byRef.Name} by reference; a port a vendor serves takes its arguments by value.");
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
        private static readonly string[] Imported =
        [
            "System", "System.Collections.Generic", "System.IO", "System.Linq", "System.Net.Http", "System.Threading", "System.Threading.Tasks",
            "Levee", "Levee.Http", "Microsoft.Extensions.Configuration", "Microsoft.Extensions.DependencyInjection",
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

        public IEnumerable<string> Namespaces => _named.Values.SelectMany(n => n).Select(full => full[..full.LastIndexOf('.')]).Where(n => !Imported.Contains(n));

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
            foreach (var reference in graph.Concat(["System.Runtime", "System.Net.Http", "System.Linq", "System.Collections"]))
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
            var rendered = Named(type);
            if (arguments.Length > 0)
            {
                rendered += "<" + string.Join(", ", arguments.Select((a, i) => Render(a, nullability?.GenericTypeArguments.ElementAtOrDefault(i), tupleNames))) + ">";
            }
            return rendered + nullable;
        }

        private string Named(Type type)
        {
            if (type.DeclaringType is { } declaring)
            {
                return $"{Named(declaring)}.{Simple(type.Name)}";
            }
            var simple = Simple(type.Name);
            return _ambiguous!.Contains(simple) ? $"global::{type.Namespace}.{simple}" : simple;
        }

        private static bool IsTuple(Type type) =>
            type.IsGenericType && type.GetGenericTypeDefinition().FullName is { } definition
            && definition.StartsWith("System.ValueTuple`", StringComparison.Ordinal) && type.GetGenericArguments().Length is > 1 and < 8;

        private static string Simple(string name) => name.IndexOf('`', StringComparison.Ordinal) is var tick and >= 0 ? name[..tick] : name;
    }

    /// <summary>The files of one vendor's adapter of one port, written as the provider docs' own integration is.</summary>
    private sealed class Scaffold(string name, Port port, string adaptersNamespace, string? testsNamespace, bool billed)
    {
        private static readonly string[] AdapterUsings = ["Levee", "Levee.Http", "Microsoft.Extensions.Configuration", "Microsoft.Extensions.DependencyInjection"];

        private static readonly string[] TestUsings =
            ["System.Collections.Concurrent", "System.Net", "System.Text", "Levee.Generated", "Microsoft.Extensions.Configuration", "Microsoft.Extensions.DependencyInjection"];

        public string Namespace => adaptersNamespace;

        public string AdapterName { get; } = Snake(name);

        private string Api => $"{name}Api";

        private string AdapterClass => $"{name}{Bare(port.Name)}";

        private string Field => char.ToLowerInvariant(name[0]) + name[1..];

        private static string Action(PortMethod method) => Snake(Verb(method));

        private static string Verb(PortMethod method) => method.Name.EndsWith("Async", StringComparison.Ordinal) && method.Name.Length > "Async".Length ? method.Name[..^"Async".Length] : method.Name;

        private string Answer(PortMethod method) => $"{name}{Verb(method)}Response";

        private string Unmapped(PortMethod method) => Literal($"{name}'s answer isn't mapped into {method.Result.Replace("global::", "", StringComparison.Ordinal)} yet.");

        /// <summary>Every type the files name of Levee's, .NET's and the test's, each written in full where the port's namespaces shadow it.</summary>
        public static readonly string[] Named =
        [
            "Levee.Result", "Levee.Error", "Levee.LeveeErrors", "Levee.AdapterAttribute", "Levee.IAdapters",
            "Levee.Http.ProviderAttribute", "Levee.Http.ProviderActionAttribute", "Levee.Http.Acts", "Levee.Http.ProviderClient", "Levee.Http.ProviderRequest",
            "System.Threading.Tasks.Task", "System.Threading.CancellationToken", "System.Uri", "System.InvalidOperationException", "System.IDisposable", "System.Func",
            "System.Net.Http.DelegatingHandler", "System.Net.Http.HttpMessageHandler", "System.Net.Http.HttpRequestMessage", "System.Net.Http.HttpResponseMessage",
            "System.Net.Http.StringContent", "System.Net.HttpStatusCode", "System.Text.Encoding", "System.Collections.Concurrent.ConcurrentQueue",
            "System.Collections.Generic.Dictionary", "Microsoft.Extensions.DependencyInjection.IServiceCollection", "Microsoft.Extensions.DependencyInjection.ServiceCollection",
            "Microsoft.Extensions.Configuration.IConfiguration", "Microsoft.Extensions.Configuration.ConfigurationBuilder",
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
            var where = port.SelectedBy is { } setting ? $"wherever {setting} is {AdapterName}" : $"wherever {port.Name} is used";
            var (services, configuration, missing) = (Q("Microsoft.Extensions.DependencyInjection.IServiceCollection"), Q("Microsoft.Extensions.Configuration.IConfiguration"),
                Q("System.InvalidOperationException"));
            var (request, response) = (Q("System.Net.Http.HttpRequestMessage"), Q("System.Net.Http.HttpResponseMessage"));
            text.Append(CultureInfo.InvariantCulture, $$"""
                public static class {{name}}Registration
                {
                    /// <summary>
                    /// {{name}}'s typed client: its address and its key, read when its first call asks for them (so a deployment that doesn't
                    /// use {{name}} sets neither), and its calls' timeouts and retries from <c>{{name}}:Calls</c>.
                    /// </summary>
                    public static {{services}} Add{{name}}(this {{services}} services, {{configuration}} configuration)
                    {
                        services.AddLeveeProvider<{{Api}}>(http => http.BaseAddress = new {{Q("System.Uri")}}(configuration["{{name}}:Url"]
                                ?? throw new {{missing}}({{Literal($"{name}:Url is {name}'s base address, ending in /: set it {where}.")}})),
                                options => configuration.GetSection("{{name}}:Calls").Bind(options))
                            .AddHttpMessageHandler(() => new {{name}}Key(configuration["{{name}}:Key"]
                                ?? throw new {{missing}}({{Literal($"{name}:Key is {name}'s API key: set it {where}.")}})));
                        return services;
                    }
                }

                internal sealed class {{name}}Key(string key) : {{Q("System.Net.Http.DelegatingHandler")}}
                {
                    protected override {{task}}<{{response}}> SendAsync({{request}} request, {{ct}} cancellationToken)
                    {
                        request.Headers.Authorization = new("Bearer", key);
                        return base.SendAsync(request, cancellationToken);
                    }
                }

                """);
            return Files.Lf(text.ToString());
        }

        public string Test()
        {
            var fake = $"Fake{name}";
            var faked = "_" + Field;
            var usings = TestUsings
                .Concat(port.Many ? ["Levee"] : [])
                .Concat(port.Namespace == testsNamespace ? [] : [port.Namespace])
                .Append(adaptersNamespace)
                .Where(n => n.Length > 0 && n != testsNamespace)
                .Distinct(StringComparer.Ordinal)
                .OrderBy(n => n.StartsWith("System", StringComparison.Ordinal) ? 0 : 1).ThenBy(n => n, StringComparer.Ordinal);
            var resolve = port.Many
                ? $"GetRequiredService<{Q("Levee.IAdapters")}<{port.Name}>>().Get({Literal(AdapterName)})"
                : $"GetRequiredService<{port.Name}>()";
            var selection = port.SelectedBy is { } setting ? $"\n            [{Literal(setting)}] = {Literal(AdapterName)}," : "";
            var (task, ct, status, queue) = (Q("System.Threading.Tasks.Task"), Q("System.Threading.CancellationToken"), Q("System.Net.HttpStatusCode"),
                Q("System.Collections.Concurrent.ConcurrentQueue"));
            var (request, response) = (Q("System.Net.Http.HttpRequestMessage"), Q("System.Net.Http.HttpResponseMessage"));
            var url = $"https://{AdapterName.Replace('_', '-')}.test/";
            var text = new StringBuilder();
            foreach (var u in usings)
            {
                text.Append(CultureInfo.InvariantCulture, $"using {u};\n");
            }
            text.Append(CultureInfo.InvariantCulture, $$"""

                namespace {{testsNamespace}};

                /// <summary>{{name}} over the wire, faked: it answers in turn, the last answer repeating, and keeps what it was sent.</summary>
                internal sealed class {{fake}} : {{Q("System.Net.Http.HttpMessageHandler")}}
                {
                    private readonly {{queue}}<({{status}} Status, string Body)> _answers = new();
                    private ({{status}} Status, string Body) _last = ({{status}}.OK, "{}");

                    public {{queue}}<(string Uri, string? Authorization)> Sent { get; } = new();

                    public {{fake}} Answers({{status}} status, string body)
                    {
                        _answers.Enqueue((status, body));
                        return this;
                    }

                    protected override {{task}}<{{response}}> SendAsync({{request}} request, {{ct}} cancellationToken)
                    {
                        Sent.Enqueue((request.RequestUri!.ToString(), request.Headers.Authorization?.ToString()));
                        var (status, body) = _answers.TryDequeue(out var next) ? _last = next : _last;
                        return {{task}}.FromResult(new {{response}}(status) { Content = new {{Q("System.Net.Http.StringContent")}}(body, {{Q("System.Text.Encoding")}}.UTF8, "application/json") });
                    }
                }

                /// <summary>
                /// {{port.Name}} through its {{name}} adapter, as the app composes it, over a fake of {{name}}'s wire: everything above the
                /// wire (the typed client, its retries, its reading of {{name}}'s answers, the adapter's mapping) is what runs in production.
                /// </summary>
                public sealed class {{name}}Tests : {{Q("System.IDisposable")}}
                {
                    private readonly {{fake}} {{faked}} = new();

                    private static {{ct}} Ct => TestContext.Current.CancellationToken;

                    public void Dispose() => {{faked}}.Dispose();

                    private async {{task}}<T> AskAsync<T>({{Q("System.Func")}}<{{port.Name}}, {{task}}<T>> ask)
                    {
                        var configuration = new {{Q("Microsoft.Extensions.Configuration.ConfigurationBuilder")}}().AddInMemoryCollection(new {{Q("System.Collections.Generic.Dictionary")}}<string, string?>
                        {{{selection}}
                            ["{{name}}:Url"] = "{{url}}",
                            ["{{name}}:Key"] = "key-1",
                            ["{{name}}:Calls:RetryDelay"] = "00:00:00",
                        }).Build();
                        var services = new {{Q("Microsoft.Extensions.DependencyInjection.ServiceCollection")}}().AddLogging().AddLeveeOperations(configuration).Add{{name}}(configuration);
                        services.ConfigureHttpClientDefaults(http => http.ConfigurePrimaryHttpMessageHandler(() => {{faked}}));
                        await using var provider = services.BuildServiceProvider();
                        await using var scope = provider.CreateAsyncScope();
                        return await ask(scope.ServiceProvider.{{resolve}});
                    }

                """);
            text.Append('\n');
            text.Append(string.Join("\n", port.Methods.Select(m =>
            {
                var arguments = string.Join(", ", m.Parameters.Select(p => p.Cancellation ? "Ct" : "default!"));
                return $$"""
                        [Fact]
                        public async {{task}} {{Verb(m)}}_answers_what_{{name}}_answered()
                        {
                            // The answer as {{name}}'s documentation shows it, for the arguments below: red until the adapter maps it.
                            {{faked}}.Answers({{status}}.OK, "{}");

                            var answered = await AskAsync(port => port.{{m.Name}}({{arguments}}){{(m.ValueTask ? ".AsTask()" : "")}});

                            Assert.True(answered.IsSuccess, answered.Error?.Message);
                            Assert.Equal(("{{url}}{{Action(m)}}", "Bearer key-1"), Assert.Single({{faked}}.Sent));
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
            yield return $"{name}:Url and {name}:Key, {(port.SelectedBy is { } s ? $"wherever {s} is {AdapterName}" : "in each deployment")}; {name}:Calls tunes its timeouts and retries.";
            if (!billed)
            {
                yield return $"Whether {name} bills each call: if it does, Billed = true on its actions (--billed writes it).";
            }
            if (tested)
            {
                yield return $"{name}Tests: the arguments each asks with, {name}'s answer to them, and the value it maps to; each is red until its mapping is written.";
            }
        }
    }

    /// <summary>The project of <paramref name="role"/> the scaffold goes in: the one named, or the app's one, else each named so the caller can say.</summary>
    private static string Destination(string root, string workingDirectory, string role, string? named, string option, string what)
    {
        var projects = Files.ProjectsOf(root, role);
        if (named is not null)
        {
            var path = Path.GetFullPath(named, workingDirectory);
            return projects.FirstOrDefault(p => p == path || Path.GetDirectoryName(p) == path.TrimEnd(Path.DirectorySeparatorChar)
                    || Path.GetFileNameWithoutExtension(p) == named)
                ?? throw new CliException($"{named} isn't one of the app's {role} projects: {string.Join(", ", projects.Select(Path.GetFileNameWithoutExtension))}.");
        }
        return projects switch
        {
            [var only] => only,
            [] => throw new CliException($"The app has no {role} project (<LeveeRole>{role}</LeveeRole>) for {what}."),
            _ => throw new CliException($"Which is {what}? The app has {projects.Count} {role} projects: {string.Join(", ", projects.Select(p => Path.GetRelativePath(root, p)))}. "
                + $"Fix: name it ({option} {Path.GetFileNameWithoutExtension(projects[0])}); nothing was written."),
        };
    }

    /// <summary>What already implements <paramref name="port"/> in the Adapter projects' sources, by name.</summary>
    private static List<string> Implementations(string root, string adapters, Port port) =>
    [
        .. Files.ProjectsOf(root, "Adapter").Prepend(adapters).Distinct(StringComparer.Ordinal)
            .SelectMany(p => Directory.EnumerateFiles(Path.GetDirectoryName(p)!, "*.cs", SearchOption.AllDirectories).Where(Source))
            .SelectMany(f => Implementing(port.Name).Matches(File.ReadAllText(f)).Select(m => m.Groups[1].Value)),
    ];

    private static Regex Implementing(string port) => new($@"\bclass\s+(\w+)[^{{;]*:[^{{;]*\b{Regex.Escape(port)}\b", RegexOptions.None, TimeSpan.FromSeconds(1));

    private static bool Source(string path) =>
        !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
        && !path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal);

    /// <summary>Whether the project's text references <paramref name="referenced"/>, by its file's name however the path's written.</summary>
    private static bool References(string text, string referenced) =>
        ProjectReference().Matches(text).Any(m => Path.GetFileName(m.Groups[1].Value.Replace('\\', '/')) == Path.GetFileName(referenced));

    private static bool ReferencesHttp(string text) => HttpReference().IsMatch(text);

    private static string Relative(string from, string to) => Path.GetRelativePath(from, to).Replace(Path.DirectorySeparatorChar, '/');

    /// <summary>The Directory.Packages.props the project's versions come from, if they're central.</summary>
    private static string? Central(string project, string root)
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

    /// <summary>Levee.Http at Levee's own version: the packages move together.</summary>
    private static string AddPackageVersion(string text)
    {
        if (text.Contains("""<PackageVersion Include="Levee.Http" """, StringComparison.Ordinal))
        {
            return text;
        }
        return LeveePackageVersion().Match(text) is { Success: true } levee
            ? text.Insert(levee.Index + levee.Length, $"{levee.Groups["indent"].Value}<PackageVersion Include=\"Levee.Http\" Version=\"{levee.Groups["version"].Value}\" />\n")
            : AddItem(text, "PackageVersion", $"""<PackageVersion Include="Levee.Http" Version="{Cli.Version}" />""");
    }

    private static string LeveeVersion(string csproj) => LeveePackageReference().Match(csproj) is { Success: true } m ? m.Groups[1].Value : Cli.Version;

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

    private sealed record Registered(string Path, Func<string, string> Edit);

    /// <summary>
    /// Where the composition root registers the app (its one statement calling <c>AddLeveeOperations</c>): the vendor's
    /// registration goes after it, as a statement of its own. Null when there's no one such statement.
    /// </summary>
    private static Registered? Registration(string composition, string name, string adaptersNamespace)
    {
        var found = Directory.EnumerateFiles(Path.GetDirectoryName(composition)!, "*.cs", SearchOption.AllDirectories).Where(Source)
            .Select(f => (Path: f, Matches: Composes().Matches(File.ReadAllText(f))))
            .Where(f => f.Matches.Count > 0)
            .ToList();
        if (found is not [{ Matches: [var statement] } file])
        {
            return null;
        }
        return new Registered(file.Path, text =>
        {
            if (text.Contains($".Add{name}(", StringComparison.Ordinal))
            {
                return text;
            }
            var at = Composes().Match(text);
            var added = text.Insert(at.Index + at.Length, $"\n{at.Groups["indent"].Value}{at.Groups["receiver"].Value}.Add{name}({at.Groups["configuration"].Value});");
            return AddUsing(added, adaptersNamespace);
        });
    }

    /// <summary>A using of <paramref name="ns"/> among the file's own, in order, unless it has one.</summary>
    internal static string AddUsing(string text, string ns)
    {
        var usings = UsingLine().Matches(text);
        if (usings.Any(u => u.Groups[1].Value == ns))
        {
            return text;
        }
        var line = $"using {ns};\n";
        if (usings.Count == 0)
        {
            return line + "\n" + text;
        }
        var before = usings.FirstOrDefault(u => !u.Groups[1].Value.StartsWith("System", StringComparison.Ordinal)
            && string.CompareOrdinal(u.Groups[1].Value, ns) > 0);
        return before is not null ? text.Insert(before.Index, line) : text.Insert(usings[^1].Index + usings[^1].Length, line);
    }

    private sealed record Selection(Func<string, string>? Edit, string? Note);

    /// <summary>
    /// The port's setting, naming the new adapter, in the one Host's settings: only where it's unset and the port has no
    /// default, since the Host doesn't start without it then. One that names another adapter is a deployment's choice, kept.
    /// </summary>
    private static Selection Select(string settings, string setting, string adapter, string? fallback)
    {
        JsonNode? json;
        try
        {
            json = JsonNode.Parse(File.ReadAllText(settings));
        }
        catch (JsonException)
        {
            json = null;
        }
        if (json is not JsonObject document)
        {
            return new(null, $"{setting} chooses the adapter: set it to {adapter} (appsettings.json isn't JSON this can edit).");
        }
        var path = setting.Split(':');
        JsonNode? at = document;
        foreach (var key in path)
        {
            at = at is JsonObject o && o.TryGetPropertyValue(key, out var next) ? next : null;
        }
        if (at is JsonValue value && value.TryGetValue<string>(out var chosen) && chosen.Trim().Length > 0)
        {
            return chosen.Trim() == adapter ? new(null, null) : new(null, $"{setting} chooses '{chosen}' in appsettings.json: set it to {adapter} where {adapter} is to serve.");
        }
        if (fallback is not null)
        {
            return new(null, $"{setting} is unset, so {fallback} serves: set it to {adapter} where {adapter} is to.");
        }
        return new(text =>
        {
            var edited = JsonNode.Parse(text)!.AsObject();
            var parent = edited;
            foreach (var key in path[..^1])
            {
                if (parent[key] is not JsonObject child)
                {
                    parent[key] = child = [];
                }
                parent = child;
            }
            parent[path[^1]] = adapter;
            return edited.ToJsonString(new JsonSerializerOptions { WriteIndented = true, IndentSize = 2, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }) + "\n";
        }, null);
    }

    /// <summary>
    /// What the command would change: each file it creates, unless one is there (kept, whatever it holds), and each it
    /// edits, by insertions alone.
    /// </summary>
    private sealed class Plan(string root)
    {
        private readonly Dictionary<string, (string? Before, string After)> _changes = new(StringComparer.Ordinal);

        public List<string> Kept { get; } = [];

        public IReadOnlyList<(string Path, string? Before, string After)> Changes =>
            [.. _changes.Where(c => c.Value.Before != c.Value.After).Select(c => (c.Key, c.Value.Before, c.Value.After))];

        public void Create(string path, string content)
        {
            if (File.Exists(path))
            {
                if (Files.Lf(File.ReadAllText(path)) != content)
                {
                    Kept.Add(path);
                }
                return;
            }
            _changes[path] = (null, content);
        }

        public void Edit(string path, Func<string, string> edit)
        {
            var before = _changes.TryGetValue(path, out var planned) ? planned.Before : Files.Lf(File.ReadAllText(path));
            _changes[path] = (before, edit(planned.After ?? before!));
        }

        public string Display(string path) => Relative(root, path);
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

    /// <summary>A type as a message names it: <c>Task&lt;int&gt;</c>.</summary>
    private static string Shown(Type type) => type.IsGenericType
        ? $"{type.Name[..type.Name.IndexOf('`', StringComparison.Ordinal)]}<{string.Join(", ", type.GetGenericArguments().Select(Shown))}>"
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

    [GeneratedRegex("""<(?:PackageReference|ProjectReference)\s+Include="(?:[^"]*[/\\])?Levee\.Http(?:\.csproj)?"[^>]*>""")]
    private static partial Regex HttpReference();

    [GeneratedRegex("""^(?<indent>[ \t]*)<PackageVersion\s+Include="Levee"\s+Version="(?<version>[^"]+)"\s*/>[ \t]*\n""", RegexOptions.Multiline)]
    private static partial Regex LeveePackageVersion();

    [GeneratedRegex("""<PackageReference\s+Include="Levee"\s+Version="([^"]+)"[^>]*>""")]
    private static partial Regex LeveePackageReference();

    private static Regex ItemLine(string kind) => new($"""^(?<indent>[ \t]*)<{kind}\s[^\n]*/>[ \t]*\n""", RegexOptions.Multiline, TimeSpan.FromSeconds(1));

    [GeneratedRegex(@"^(?<indent>[ \t]*)(?<receiver>[\w.]+)\.AddLeveeOperations\((?<configuration>[^;\n]*)\);", RegexOptions.Multiline)]
    private static partial Regex Composes();

    [GeneratedRegex(@"^using\s+([\w.]+);[ \t]*\n", RegexOptions.Multiline)]
    private static partial Regex UsingLine();
}
