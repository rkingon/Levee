using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Hosting;

namespace Levee.Web.Vite;

/// <summary>
/// Where Levee's Vite plugin puts a web's assets, and where the host finds them: one place, so the plugin's config and the
/// host's links can't disagree. ui/.levee/vite.js holds the same values.
/// </summary>
internal static class ViteLayout
{
    /// <summary>The script every page loads, relative to the Vite project.</summary>
    public const string Script = "src/main.ts";

    /// <summary>The stylesheet every page links in its head, relative to the Vite project.</summary>
    public const string Styles = "src/main.css";

    /// <summary>Where the build is served from, and where it's written under the web root.</summary>
    public const string BuildBase = "/dist/";

    /// <summary>Where pages reach Vite's dev server, proxied on the host's own origin: Vite's base in development.</summary>
    public const string DevBase = "/_vite/";

    /// <summary>The hashed files Vite writes under the build, served with an immutable cache header.</summary>
    public const string Assets = "assets";

    public static string BuildDirectory(IWebHostEnvironment environment) => Path.Combine(environment.WebRootPath ?? Path.Combine(environment.ContentRootPath, "wwwroot"), BuildBase.Trim('/'));

    public static string ManifestPath(IWebHostEnvironment environment) => Path.Combine(BuildDirectory(environment), ".vite", "manifest.json");
}

/// <summary>An entry's files as a page links them: its script, the stylesheets it pulls in, and the chunks it imports statically.</summary>
internal sealed record ViteEntry(string File, IReadOnlyList<string> Styles, IReadOnlyList<string> Preloads);

/// <summary>
/// The build's <c>.vite/manifest.json</c>, read once. A lazy chunk (an element's module) is never preloaded: a page fetches
/// it the first time it shows the tag.
/// </summary>
internal sealed class ViteManifest(IWebHostEnvironment environment)
{
    private readonly Lazy<IReadOnlyDictionary<string, Chunk>> _chunks = new(() => Read(ViteLayout.ManifestPath(environment)));
    private readonly ConcurrentDictionary<string, ViteEntry> _entries = new(StringComparer.Ordinal);

    public ViteEntry Entry(string name) => _entries.GetOrAdd(name, Resolve);

    private ViteEntry Resolve(string name)
    {
        var chunks = _chunks.Value;
        if (!chunks.TryGetValue(name, out var root))
        {
            throw new InvalidOperationException(WebChecks.EntryMissing.Format(ViteLayout.ManifestPath(environment), name));
        }
        var styles = new List<string>();
        var preloads = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        void Walk(Chunk chunk, bool isRoot)
        {
            foreach (var css in chunk.Css ?? [])
            {
                if (!styles.Contains(ViteLayout.BuildBase + css))
                {
                    styles.Add(ViteLayout.BuildBase + css);
                }
            }
            if (!isRoot)
            {
                preloads.Add(ViteLayout.BuildBase + chunk.File);
            }
            foreach (var import in chunk.Imports ?? [])
            {
                if (seen.Add(import) && chunks.TryGetValue(import, out var child))
                {
                    Walk(child, isRoot: false);
                }
            }
        }
        Walk(root, isRoot: true);
        return new ViteEntry(ViteLayout.BuildBase + root.File, styles, preloads);
    }

    /// <summary>What's wrong with the build a production web starts with: the manifest, the entries every page links, and their files.</summary>
    public static IReadOnlyList<string> Problems(IWebHostEnvironment environment)
    {
        var path = ViteLayout.ManifestPath(environment);
        if (!File.Exists(path))
        {
            return [WebChecks.ManifestMissing.Format(path)];
        }
        var chunks = Read(path);
        var directory = ViteLayout.BuildDirectory(environment);
        var problems = new List<string>();
        foreach (var entry in new[] { ViteLayout.Script, ViteLayout.Styles })
        {
            if (!chunks.TryGetValue(entry, out var chunk))
            {
                problems.Add(WebChecks.EntryMissing.Format(path, entry));
                continue;
            }
            var files = new[] { chunk.File }.Concat(chunk.Css ?? []).Concat((chunk.Imports ?? []).Select(i => chunks.TryGetValue(i, out var c) ? c.File : i));
            foreach (var file in files.Distinct(StringComparer.Ordinal))
            {
                if (!File.Exists(Path.Combine(directory, file)))
                {
                    problems.Add(WebChecks.AssetMissing.Format(path, file, directory));
                }
            }
        }
        return problems;
    }

    private static Dictionary<string, Chunk> Read(string path)
    {
        if (!File.Exists(path))
        {
            throw new InvalidOperationException(WebChecks.ManifestMissing.Format(path));
        }
        using var stream = File.OpenRead(path);
        return JsonSerializer.Deserialize<Dictionary<string, Chunk>>(stream) ?? [];
    }

    private sealed record Chunk(
        [property: JsonPropertyName("file")] string File,
        [property: JsonPropertyName("css")] string[]? Css,
        [property: JsonPropertyName("imports")] string[]? Imports);
}
