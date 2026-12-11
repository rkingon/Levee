using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Hosting;

namespace Levee.Web.Vite;

/// <summary>
/// The component images the web's Vite built, from its <c>.vite/images.json</c>, read once: each image's fallback file
/// and its variants by type, every file relative to the build.
/// </summary>
internal sealed class ViteImages(IWebHostEnvironment environment)
{
    /// <summary>Metadata the generator writes for each image an assembly's components show.</summary>
    public const string Metadata = "Levee.Web.Image";

    private readonly Lazy<IReadOnlyDictionary<string, Built>> _built = new(() => Read(Path(environment)) ?? new Dictionary<string, Built>());

    /// <summary>The root component's assembly, set by MapLeveeWeb: with the web's own, where the images its pages may show are found.</summary>
    public Assembly? App { get; set; }

    public Built Of(ComponentImage image) =>
        _built.Value.TryGetValue(image.Key, out var built)
            ? built
            : throw new InvalidOperationException(WebChecks.ImageNotBuilt.Format(image.Key, Path(environment)));

    public static string Path(IWebHostEnvironment environment) => System.IO.Path.Combine(ViteLayout.BuildDirectory(environment), ".vite", "images.json");

    /// <summary>
    /// What's wrong with the images a production web starts with: one its assemblies show that the build lacks, or a file
    /// missing. Its assemblies are its own (the application's) and its root component's, never the process's entry assembly,
    /// which in a test process referencing several webs is none of them.
    /// </summary>
    public static IReadOnlyList<string> Problems(IWebHostEnvironment environment, Assembly? app) =>
        Problems(environment, new[] { app, Own(environment) }.OfType<Assembly>().Distinct());

    private static Assembly? Own(IWebHostEnvironment environment)
    {
        if (string.IsNullOrEmpty(environment.ApplicationName))
        {
            return null;
        }
        try
        {
            return Assembly.Load(new AssemblyName(environment.ApplicationName));
        }
        // Named for an assembly the process doesn't have (a test's own name for its web): the root component's alone.
        catch (Exception e) when (e is FileNotFoundException or FileLoadException or BadImageFormatException)
        {
            return null;
        }
    }

    internal static IReadOnlyList<string> Problems(IWebHostEnvironment environment, IEnumerable<Assembly> roots)
    {
        var path = Path(environment);
        var built = Read(path);
        var problems = new List<string>();
        foreach (var key in Keys(roots))
        {
            if (built is null || !built.ContainsKey(key))
            {
                problems.Add(WebChecks.ImageMissing.Format(key, path));
            }
        }
        var directory = ViteLayout.BuildDirectory(environment);
        foreach (var file in (built ?? new Dictionary<string, Built>()).Values.SelectMany(b => b.Files).Distinct(StringComparer.Ordinal))
        {
            if (!File.Exists(System.IO.Path.Combine(directory, file)))
            {
                problems.Add(WebChecks.AssetMissing.Format(path, file, directory));
            }
        }
        return problems;
    }

    private static bool Platform(string name) =>
        name is "mscorlib" or "netstandard" || name.StartsWith("System", StringComparison.Ordinal) || name.StartsWith("Microsoft.", StringComparison.Ordinal);

    /// <summary>The image keys the roots and the assemblies they reference, transitively, show.</summary>
    internal static IEnumerable<string> Keys(IEnumerable<Assembly> roots)
    {
        var pending = new Queue<Assembly>(roots);
        var seen = new HashSet<string>(pending.Select(a => a.GetName().Name!), StringComparer.Ordinal);
        var keys = new SortedSet<string>(StringComparer.Ordinal);
        while (pending.Count > 0)
        {
            var assembly = pending.Dequeue();
            foreach (var metadata in assembly.GetCustomAttributes<AssemblyMetadataAttribute>())
            {
                if (metadata.Key == Metadata && metadata.Value is { Length: > 0 } key)
                {
                    keys.Add(key);
                }
            }
            foreach (var name in assembly.GetReferencedAssemblies())
            {
                // A Web project that only renders another's component references no Levee type, so every app assembly is walked; the platform's aren't the app's.
                if (Platform(name.Name!) || !seen.Add(name.Name!))
                {
                    continue;
                }
                Assembly referenced;
                try
                {
                    referenced = Assembly.Load(name);
                }
                catch (Exception e) when (e is FileNotFoundException or FileLoadException or BadImageFormatException)
                {
                    continue;
                }
                pending.Enqueue(referenced);
            }
        }
        return keys;
    }

    private static Dictionary<string, Built>? Read(string path)
    {
        if (!File.Exists(path))
        {
            return null;
        }
        using var stream = File.OpenRead(path);
        return JsonSerializer.Deserialize<Dictionary<string, Built>>(stream) ?? [];
    }

    internal sealed record Built(
        [property: JsonPropertyName("src")] string Src,
        [property: JsonPropertyName("type")] string Type,
        [property: JsonPropertyName("sources")] Source[]? Sources)
    {
        public IEnumerable<string> Files => [Src, .. (Sources ?? []).SelectMany(s => s.Srcset.Select(c => c.File))];
    }

    internal sealed record Source(
        [property: JsonPropertyName("type")] string Type,
        [property: JsonPropertyName("srcset")] Candidate[] Srcset);

    internal sealed record Candidate(
        [property: JsonPropertyName("file")] string File,
        [property: JsonPropertyName("width")] int Width);
}
