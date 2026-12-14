using System.Reflection;

namespace Levee.Cli;

/// <summary>
/// The modules of Levee's own the app's Hosts compose, read from what their builds publish (<c>LeveeComposedModule</c>, the
/// generator's, on each composition root): dev runs none of the app's code to learn them.
/// </summary>
internal static class DevModules
{
    public static async Task<IReadOnlyList<DevDatabase.ComposedModule>> ReadAsync(IEnumerable<string> hosts, CancellationToken ct)
    {
        var composed = new Dictionary<string, DevDatabase.ComposedModule>(StringComparer.Ordinal);
        foreach (var host in hosts.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))
        {
            var build = await CatalogCommand.BuildAsync(host, noBuild: true, ct);
            var graph = CatalogCommand.Graph(build.Target, build.Packages);
            using var context = new MetadataLoadContext(new PathAssemblyResolver([.. CatalogCommand.Frameworks(), .. graph]));
            foreach (var path in graph)
            {
                foreach (var attribute in context.LoadFromAssemblyPath(path).GetCustomAttributesData()
                    .Where(a => a.AttributeType.FullName == "Levee.LeveeComposedModuleAttribute" && a.ConstructorArguments.Count == 2))
                {
                    var name = (string)attribute.ConstructorArguments[0].Value!;
                    var schema = (int)attribute.ConstructorArguments[1].Value!;
                    composed[name] = new(name, Math.Max(schema, composed.TryGetValue(name, out var seen) ? seen.Schema : 0));
                }
            }
        }
        return [.. composed.Values.OrderBy(m => m.Name, StringComparer.Ordinal)];
    }
}
