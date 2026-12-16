using System.Reflection;

namespace Levee.Cli;

/// <summary>
/// The modules of Levee's own the app's Hosts compose, and the ports each provides, read from what their builds publish
/// (<c>LeveeComposedModule</c>, the generator's, on each composition root): dev runs none of the app's code to learn them.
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
            foreach (var module in graph.SelectMany(path => Published(context.LoadFromAssemblyPath(path))))
            {
                composed[module.Name] = composed.TryGetValue(module.Name, out var seen)
                    ? new(module.Name, Math.Max(module.Schema, seen.Schema), [.. seen.Provides.Union(module.Provides, StringComparer.Ordinal).Order(StringComparer.Ordinal)])
                    : module;
            }
        }
        return [.. composed.Values.OrderBy(m => m.Name, StringComparer.Ordinal)];
    }

    /// <summary>The modules <paramref name="assembly"/>'s build says its composition root composes, read as metadata alone.</summary>
    internal static IEnumerable<DevDatabase.ComposedModule> Published(Assembly assembly) =>
        assembly.GetCustomAttributesData()
            .Where(a => a.AttributeType.FullName == typeof(LeveeComposedModuleAttribute).FullName && a.ConstructorArguments.Count == 3)
            .Select(a => new DevDatabase.ComposedModule((string)a.ConstructorArguments[0].Value!, (int)a.ConstructorArguments[1].Value!,
                [.. ((IEnumerable<CustomAttributeTypedArgument>)a.ConstructorArguments[2].Value!).Select(p => ((Type)p.Value!).FullName!).Order(StringComparer.Ordinal)]));
}
