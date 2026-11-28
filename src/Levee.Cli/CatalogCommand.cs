using System.Diagnostics;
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
internal static partial class CatalogCommand
{
    public static async Task RunAsync(Args args, string workingDirectory, TextWriter output)
    {
        var (target, project) = await TargetAsync(args, workingDirectory);
        var operations = Read(target);
        if (args.Flag("write"))
        {
            var path = CatalogFile.Beside(project ?? throw new CliException(
                "--write puts catalog.json beside the project it's the catalog of. Fix: name the project (its .csproj), or run it inside the app for its one Host."));
            CatalogFile.Write(path, operations);
            await output.WriteLineAsync($"  write  {path}");
            return;
        }
        if (args.Flag("json"))
        {
            await output.WriteAsync(CatalogFile.Serialize(operations));
            return;
        }
        if (operations.Count == 0)
        {
            await output.WriteLineAsync($"No operations in {target}.");
            return;
        }
        string[] header = ["NAME", "ACCESS", "EFFECTS", "IDEMPOTENCY", "SCOPE", "HANDLED", "SUMMARY"];
        var rows = operations.Select(o => new[]
        {
            o.Name, o.Access, CatalogNames.Of(o.Effects), CatalogNames.Of(o.Idempotency),
            CatalogNames.Of(o.Scope) + (o.Internal ? ", internal" : "") + (o.Streams ? ", streams" : ""),
            o.Handled ? "yes" : "NO", o.Summary,
        }).ToList();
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
    private static async Task<(string Target, string? Project)> TargetAsync(Args args, string workingDirectory)
    {
        var target = args.Count > 0 ? Path.GetFullPath(args.Positional(0, "the host"), workingDirectory) : null;
        var project = target switch
        {
            null => Files.OneProjectOf(Files.AppRoot(workingDirectory), "Host"),
            _ when target.EndsWith(".csproj", StringComparison.Ordinal) => target,
            _ when Directory.Exists(target) && Directory.GetFiles(target, "*.csproj") is [var only] => only,
            _ when Directory.Exists(target) && Directory.GetFiles(target, "*.csproj") is [var first, ..] =>
                throw new CliException($"{target} holds several projects. Fix: name the one to read: dotnet levee catalog {first}"),
            _ => null,
        };
        var read = project is not null ? await BuildAsync(project, args.Flag("no-build"))
            : Directory.Exists(target) || File.Exists(target) ? target!
            : throw new CliException($"{target} isn't a project, an assembly or a directory.");
        return (read, project);
    }

    /// <param name="Scope">Whose rows it sees: <c>input</c>, <c>caller</c>, <c>unscoped</c> (none) or <c>platform</c> (every tenant's).</param>
    /// <param name="Type">Its input's type: a record in <paramref name="Types"/>.</param>
    /// <param name="Result">What it answers with, or each item a subscription streams.</param>
    /// <param name="Errors">The codes its handler declares it fails with; Levee's own come on top of every operation's.</param>
    /// <param name="Refusals">What the access policy and admissions may refuse it with, before it runs: every operation's alike.</param>
    /// <param name="Types">Every named type its input and result reach, by name.</param>
    internal sealed record OperationView(string Name, string Access, [property: JsonConverter(typeof(CatalogNames.EffectsJson))] Effects Effects,
        Idempotency Idempotency, bool Platform, OperationScope Scope, bool Internal, bool Streams,
        bool Handled, string Summary, string Type, TypeRef Result, IReadOnlyList<string> Errors, IReadOnlyList<string> Refusals,
        IReadOnlyDictionary<string, TypeShape> Types);

    /// <summary>
    /// The operations <paramref name="target"/> serves: every roled assembly it references, transitively, which is what its
    /// composition saw and catalogs. An assembly (a project's build) is that assembly's references; a directory is every
    /// assembly in it, each with its own. A reference is found beside the target, else where a deps.json there says restore put
    /// it (a library's output holds its project references but not its packages, and a package may be the app's own Contracts).
    /// An assembly beside it that nothing references isn't the target's, however its role.
    /// </summary>
    /// <param name="packages">Where restore puts packages; by default NuGet's global folder.</param>
    internal static IReadOnlyList<OperationView> Read(string target, string? packages = null)
    {
        var assembly = File.Exists(target);
        var directory = assembly ? Path.GetDirectoryName(Path.GetFullPath(target))! : target;
        string[] roots = assembly ? [Path.GetFullPath(target)] : Directory.GetFiles(directory, "*.dll");
        var deps = assembly
            ? Path.ChangeExtension(roots[0], ".deps.json") is var own && File.Exists(own) ? [own] : []
            : Directory.GetFiles(directory, "*.deps.json");
        var restored = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in deps.SelectMany(d => Restored(d, packages ?? PackagesFolder())))
        {
            restored.TryAdd(Path.GetFileNameWithoutExtension(path), path);
        }
        var graph = Referenced(roots, directory, restored);
        using var context = new MetadataLoadContext(new PathAssemblyResolver([.. Frameworks(), .. graph]));
        try
        {
            return Read(context, [.. graph.Where(Roled)]);
        }
        catch (FileNotFoundException e)
        {
            var missing = Quoted().Match(e.Message) is { Success: true } m ? new AssemblyName(m.Groups[1].Value).Name : e.FileName ?? "an assembly";
            throw new CliException($"Can't read the operations in {target}: they reference {missing}, which isn't beside them or where a deps.json there says restore put it. "
                + "Fix: point at the project or its directory (dotnet levee catalog src/App.Composition), which is built and read with everything it references.");
        }
    }

    /// <summary>
    /// The roots and every assembly they reference, transitively, that's beside them or restored: by the references in their
    /// metadata, so nothing is loaded. What's beside wins over restore's copy; what's neither (a framework's) the resolver finds.
    /// </summary>
    private static List<string> Referenced(IEnumerable<string> roots, string directory, Dictionary<string, string> restored)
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
                    pending.Enqueue(package);
                }
            }
        }
        return found;
    }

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

    private static List<OperationView> Read(MetadataLoadContext context, string[] roledAssemblies)
    {
        var roled = roledAssemblies.Select(context.LoadFromAssemblyPath).ToList();
        var generated = roled.SelectMany(a => a.GetCustomAttributesData()).ToList();
        var handled = generated
            .Where(d => d.AttributeType.FullName == "Levee.LeveeHandlesAttribute")
            .Select(d => ((Type)d.ConstructorArguments[0].Value!).FullName)
            .ToHashSet(StringComparer.Ordinal);
        // The same set the generated composition hands the catalog: every roled assembly's.
        List<string> refusals = [.. generated
            .Where(d => d.AttributeType.FullName == "Levee.LeveeRefusesAttribute")
            .Select(d => (string)d.ConstructorArguments[0].Value!)
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)];
        var contracts = generated
            .Where(d => d.AttributeType.FullName == "Levee.LeveeContractAttribute")
            .GroupBy(d => ((Type)d.ConstructorArguments[0].Value!).FullName!, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Count() == 1
                ? (string)g.Single().ConstructorArguments[1].Value!
                : throw new CliException($"{g.Key} has {g.Count()} contracts in its build, where the generator writes one: one is written by hand (LEVEE020)."), StringComparer.Ordinal);

        return [.. roled.SelectMany(Types)
            .Select(t => (Type: t, Attribute: t.GetCustomAttributesData().FirstOrDefault(d => d.AttributeType.FullName == "Levee.OperationAttribute")))
            .Where(x => x.Attribute is not null)
            .Select(x => View(x.Type, x.Attribute!, handled.Contains(x.Type.FullName!), refusals,
                Contract(x.Type, contracts.GetValueOrDefault(x.Type.FullName!))))
            .OrderBy(o => o.Name, StringComparer.Ordinal)];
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
        return new OperationView(
            (string)attribute.ConstructorArguments[0].Value!,
            (string)attribute.ConstructorArguments[1].Value!,
            effects,
            idempotency,
            named.TryGetValue("Platform", out var p) && p is true,
            p is true ? OperationScope.Platform
                : named.TryGetValue("Unscoped", out var u) && u is true ? OperationScope.Unscoped
                : named.TryGetValue("CallerScoped", out var c) && c is true ? OperationScope.Caller
                : OperationScope.Input,
            named.TryGetValue("Internal", out var internalValue) && internalValue is true,
            streams,
            handled,
            named.TryGetValue("Summary", out var s) && s is string summary ? summary : "",
            contract.Input,
            contract.Result,
            errors,
            refusals,
            contract.Types.OrderBy(t => t.Key, StringComparer.Ordinal).ToDictionary(t => t.Key, t => t.Value, StringComparer.Ordinal));
    }

    private static List<string> Restored(string depsJson, string packages)
    {
        List<string> found = [];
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
                    found.AddRange(runtime.EnumerateObject().Select(asset => Path.Combine(packages, folder, asset.Name)).Where(File.Exists));
                }
            }
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException)
        {
            // Not a deps.json the SDK wrote: the assemblies beside it are all there is to read.
        }
        return found;
    }

    private static string PackagesFolder() =>
        Environment.GetEnvironmentVariable("NUGET_PACKAGES") is { Length: > 0 } folder
            ? folder
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".nuget", "packages");

    /// <summary>
    /// One version of every shared framework beside the tool's runtime, an app's ASP.NET Core not being in its output: the
    /// runtime's own version where there is one, else the latest. Two versions of one framework load its core twice.
    /// </summary>
    private static IEnumerable<string> Frameworks()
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
    private static bool Roled(string path)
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
                        && metadata.StringComparer.Equals(reference.Namespace, "Levee") && metadata.StringComparer.Equals(reference.Name, "LeveeRoleAttribute"),
                    HandleKind.TypeDefinition => metadata.GetTypeDefinition((TypeDefinitionHandle)type) is var definition
                        && metadata.StringComparer.Equals(definition.Namespace, "Levee") && metadata.StringComparer.Equals(definition.Name, "LeveeRoleAttribute"),
                    _ => false,
                };
            });
        }
        catch (BadImageFormatException)
        {
            return false;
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

    /// <summary>Builds the project (unless told not to) and returns its assembly's path.</summary>
    internal static async Task<string> BuildAsync(string project, bool noBuild)
    {
        var start = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true };
        // -getProperty alone only evaluates; with a target it reports the property after running it.
        foreach (var argument in noBuild ? ["msbuild", project, "-getProperty:TargetPath"] : new[] { "build", project, "-t:Build", "-getProperty:TargetPath" })
        {
            start.ArgumentList.Add(argument);
        }
        start.ArgumentList.Add("-nologo");
        using var process = Process.Start(start) ?? throw new CliException("Couldn't start dotnet.");
        var stdout = await process.StandardOutput.ReadToEndAsync();
        var stderr = await process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        var path = stdout.Trim().Split('\n').LastOrDefault()?.Trim();
        if (process.ExitCode != 0 || path is null || !File.Exists(path))
        {
            throw new CliException($"Building {Path.GetFileName(project)} failed:{Environment.NewLine}{stdout}{stderr}".TrimEnd());
        }
        return path;
    }
}
