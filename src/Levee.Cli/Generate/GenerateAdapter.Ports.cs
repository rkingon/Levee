using System.Reflection;

namespace Levee.Cli;

internal static partial class GenerateAdapter
{
    /// <summary>The port as its build declares it, every method the adapter implements with its C# signature.</summary>
    internal sealed record Port(string Name, string FullName, string Namespace, string Project, string? SelectedBy, string? Default, bool Many,
        IReadOnlyList<PortMethod> Methods, IReadOnlyList<string> Namespaces, IReadOnlySet<string> Shadowed)
    {
        public bool Selected => SelectedBy is not null;
    }

    /// <param name="Returns">As C# writes it: <c>Task&lt;Result&lt;ShippingRate&gt;&gt;</c>.</param>
    /// <param name="Result">What its <c>Result</c> carries: <c>ShippingRate</c>.</param>
    internal sealed record PortMethod(string Name, string Returns, bool ValueTask, string Result, IReadOnlyList<PortParameter> Parameters)
    {
        /// <summary>The parameter the port marks <c>[SendId]</c>, which a keyed or once action's key is.</summary>
        public PortParameter? SendId => Parameters.FirstOrDefault(p => p.SendId);
    }

    /// <param name="Clr">Its type's full name, as reflection has it: <c>System.String</c>.</param>
    internal sealed record PortParameter(string Name, string Type, bool Cancellation, bool SendId, string Clr);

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
                + "Fix: name an interface in Application marked [Port], by its name or its full name (Acme.Application.IShippingRates)."),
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
        // Scaffolded as a whole answer, a stream would wait out the vendor and be read at once.
        if (result.GetGenericArguments()[0] is { IsGenericType: true } carried && carried.GetGenericTypeDefinition().FullName == "System.Collections.Generic.IAsyncEnumerable`1")
        {
            throw new CliException($"{port.Name}.{method.Name} answers a stream, {Shown(returns)}, and this writes only actions answered whole. "
                + "Fix: write this adapter by hand, its action answering ProviderStream<T> from StreamAsync (providers.md#a-streamed-answer).");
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
            [.. parameterShapes.Select(x => new PortParameter(Identifier(x.p.Name!), x.Shape(), x.p.ParameterType.FullName == "System.Threading.CancellationToken",
                x.p.GetCustomAttributesData().Any(a => a.AttributeType.FullName == "Levee.SendIdAttribute"), x.p.ParameterType.FullName ?? ""))]);
    }

    private static readonly Dictionary<string, string> Keywords = new(StringComparer.Ordinal)
    {
        ["System.Boolean"] = "bool", ["System.Byte"] = "byte", ["System.SByte"] = "sbyte", ["System.Char"] = "char", ["System.Decimal"] = "decimal",
        ["System.Double"] = "double", ["System.Single"] = "float", ["System.Int16"] = "short", ["System.UInt16"] = "ushort", ["System.Int32"] = "int",
        ["System.UInt32"] = "uint", ["System.Int64"] = "long", ["System.UInt64"] = "ulong", ["System.Object"] = "object", ["System.String"] = "string",
    };

    /// <summary>The C# keyword for a type, as a port declares it, or null.</summary>
    private static string? Keyword(Type type) => Keywords.GetValueOrDefault(type.FullName ?? "");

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
        private static readonly string[] Http = ["Acts", "ProviderActionAttribute", "ProviderAttribute", "ProviderClient", "ProviderOptions", "ProviderReply", "ProviderRequest",
            "StandInAttribute", "StandInAnswer", "StandInRequest", "Vendor"];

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
            if (Keyword(type) is not null || IsTuple(type) || type.FullName?.StartsWith("System.Nullable`", StringComparison.Ordinal) == true)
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
            if (Keyword(type) is { } keyword)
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
}
