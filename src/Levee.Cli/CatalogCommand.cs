using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Levee.Cli;

/// <summary>
/// <c>dotnet levee catalog</c>: the operations a Host serves, read from its build's metadata. Nothing of the app runs: the
/// same attributes the generator reads, from every roled assembly beside the Host's.
/// </summary>
internal static partial class CatalogCommand
{
    public static async Task RunAsync(Args args, string workingDirectory, TextWriter output)
    {
        var target = args.Count > 0 ? Path.GetFullPath(args.Positional(0, "the host"), workingDirectory) : null;
        var directory = target switch
        {
            null => Path.GetDirectoryName(await BuildAsync(Files.OneProjectOf(Files.AppRoot(workingDirectory), "Host"), args.Flag("no-build")))!,
            _ when Directory.Exists(target) && Directory.GetFiles(target, "*.csproj") is [var project] => Path.GetDirectoryName(await BuildAsync(project, args.Flag("no-build")))!,
            _ when Directory.Exists(target) && Directory.GetFiles(target, "*.csproj") is [var first, ..] =>
                throw new CliException($"{target} holds several projects. Fix: name the one to read: dotnet levee catalog {first}"),
            _ when Directory.Exists(target) => target,
            _ when target.EndsWith(".csproj", StringComparison.Ordinal) => Path.GetDirectoryName(await BuildAsync(target, args.Flag("no-build")))!,
            _ when File.Exists(target) => Path.GetDirectoryName(target)!,
            _ => throw new CliException($"{target} isn't a project, an assembly or a directory."),
        };

        var operations = Read(directory);
        if (args.Flag("json"))
        {
            await output.WriteLineAsync(JsonSerializer.Serialize(operations, LeveeJson.Options));
            return;
        }
        if (operations.Count == 0)
        {
            await output.WriteLineAsync($"No operations in {directory}.");
            return;
        }
        string[] header = ["NAME", "ACCESS", "EFFECTS", "IDEMPOTENCY", "SCOPE", "HANDLED", "SUMMARY"];
        var rows = operations.Select(o => new[]
        {
            o.Name, o.Access, o.Effects, o.Idempotency, o.Scope + (o.Internal ? ", internal" : "") + (o.Streams ? ", streams" : ""),
            o.Handled ? "yes" : "NO", o.Summary,
        }).ToList();
        var widths = header.Select((h, i) => rows.Select(r => r[i].Length).Append(h.Length).Max()).ToArray();
        foreach (var row in rows.Prepend(header))
        {
            await output.WriteLineAsync(string.Join("  ", row.Select((cell, i) => i == row.Length - 1 ? cell : cell.PadRight(widths[i]))).TrimEnd());
        }
    }

    /// <param name="Scope">Whose rows it sees: <c>input</c>, <c>caller</c>, <c>unscoped</c> (none) or <c>platform</c> (every tenant's).</param>
    internal sealed record OperationView(string Name, string Access, string Effects, string Idempotency, bool Platform, string Scope, bool Internal, bool Streams,
        bool Handled, string Summary, string Type, string Result);

    /// <param name="packages">Where restore puts packages; by default NuGet's global folder.</param>
    internal static IReadOnlyList<OperationView> Read(string directory, string? packages = null)
    {
        var assemblies = Directory.GetFiles(directory, "*.dll");
        // A library's output (a Composition project's) holds its project references but not its packages or frameworks.
        var restored = Directory.GetFiles(directory, "*.deps.json").SelectMany(deps => Restored(deps, packages ?? PackagesFolder()));
        using var context = new MetadataLoadContext(new PathAssemblyResolver([.. Frameworks(), .. restored, .. assemblies]));
        try
        {
            return Read(context, assemblies);
        }
        catch (FileNotFoundException e)
        {
            var missing = Quoted().Match(e.Message) is { Success: true } m ? new AssemblyName(m.Groups[1].Value).Name : e.FileName ?? "an assembly";
            throw new CliException($"Can't read the operations in {directory}: they reference {missing}, which isn't beside them or where a deps.json there says restore put it. "
                + "Fix: point at the project or its directory (dotnet levee catalog src/App.Composition), which is built and read with everything it references.");
        }
    }

    [GeneratedRegex("'([^']+)'")]
    private static partial Regex Quoted();

    private static List<OperationView> Read(MetadataLoadContext context, string[] assemblies)
    {
        var roled = assemblies.Select(path => Load(context, path)).OfType<Assembly>()
            .Where(a => a.GetCustomAttributesData().Any(d => d.AttributeType.FullName == "Levee.LeveeRoleAttribute"))
            .ToList();
        var handled = roled.SelectMany(a => a.GetCustomAttributesData())
            .Where(d => d.AttributeType.FullName == "Levee.LeveeHandlesAttribute")
            .Select(d => ((Type)d.ConstructorArguments[0].Value!).FullName)
            .ToHashSet(StringComparer.Ordinal);

        return [.. roled.SelectMany(Types)
            .Select(t => (Type: t, Attribute: t.GetCustomAttributesData().FirstOrDefault(d => d.AttributeType.FullName == "Levee.OperationAttribute")))
            .Where(x => x.Attribute is not null)
            .Select(x => View(x.Type, x.Attribute!, handled.Contains(x.Type.FullName!)))
            .OrderBy(o => o.Name, StringComparer.Ordinal)];
    }

    private static OperationView View(Type type, CustomAttributeData attribute, bool handled)
    {
        var named = attribute.NamedArguments.ToDictionary(a => a.MemberName, a => a.TypedValue.Value);
        var effects = named.TryGetValue("Effects", out var e) ? Convert.ToInt32(e, System.Globalization.CultureInfo.InvariantCulture) : 1;
        var idempotency = named.TryGetValue("Idempotency", out var i) ? Convert.ToInt32(i, System.Globalization.CultureInfo.InvariantCulture) : 0;
        var contract = type.GetInterfaces().FirstOrDefault(t => t.IsGenericType && t.GetGenericTypeDefinition().FullName is "Levee.IOperation`1" or "Levee.ISubscription`1");
        var streams = contract?.GetGenericTypeDefinition().FullName == "Levee.ISubscription`1";
        var result = contract?.GetGenericArguments()[0].Name ?? "?";
        return new OperationView(
            (string)attribute.ConstructorArguments[0].Value!,
            (string)attribute.ConstructorArguments[1].Value!,
            string.Join("|", new[] { (1, "read"), (2, "write"), (4, "external") }.Where(f => (effects & f.Item1) != 0).Select(f => f.Item2)),
            ((Idempotency)idempotency).ToString().ToLowerInvariant(),
            named.TryGetValue("Platform", out var p) && p is true,
            p is true ? "platform"
                : named.TryGetValue("Unscoped", out var u) && u is true ? "unscoped"
                : named.TryGetValue("CallerScoped", out var c) && c is true ? "caller"
                : "input",
            named.TryGetValue("Internal", out var internalValue) && internalValue is true,
            streams,
            handled,
            named.TryGetValue("Summary", out var s) && s is string summary ? summary : "",
            type.FullName!,
            result);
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

    private static Assembly? Load(MetadataLoadContext context, string path)
    {
        try
        {
            return context.LoadFromAssemblyPath(path);
        }
        catch (BadImageFormatException)
        {
            return null;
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
    private static async Task<string> BuildAsync(string project, bool noBuild)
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
