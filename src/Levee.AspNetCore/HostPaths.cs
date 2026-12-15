using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Levee.AspNetCore;

internal static class HostPaths
{
    public static readonly StartupCheck NotAPath = new("Operations",
        "AddLeveeOperations' o.Paths.{0} is {1}, and {2}: each of the Host's paths is its own route, written from the root of wherever the Host is "
        + "mounted (a proxy's X-Forwarded-Prefix, UsePathBase), so it's under that mount however it's reached. "
        + "Fix: builder.Services.AddLeveeOperations(builder.Configuration, o => o.Paths.{0} = \"/<your-path>\"), or leave it as it was, {3}.");

    public static readonly StartupCheck Overlapping = new("Operations",
        "AddLeveeOperations' o.Paths.{0} ({1}) meets o.Paths.{2} ({3}): the same route, or one beneath the operations', so one would answer "
        + "the other's requests. Fix: give the one the app set a path of its own, "
        + "builder.Services.AddLeveeOperations(builder.Configuration, o => o.Paths.{0} = \"/<your-path>\").");

    public static readonly StartupCheck Taken = new("Operations",
        "AddLeveeOperations' o.Paths.{0} answers {1}, which {2} answers too, so one of them would never run, or neither would (an ambiguous match). "
        + "Fix: give it a path of its own, builder.Services.AddLeveeOperations(builder.Configuration, o => o.Paths.{0} = \"/<your-path>\"), or move the other.");

    /// <summary>An endpoint the Host maps at <c>o.Paths.</c><paramref name="name"/>, as its metadata.</summary>
    public static LeveeRoute Route(string name, Func<IServiceProvider, IEnumerable<IReadOnlyDictionary<string, string>>>? values = null) =>
        new($"moved by builder.Services.AddLeveeOperations(builder.Configuration, o => o.Paths.{name} = \"/<your-path>\")",
            (path, theirs) => HostPaths.Taken.Format(name, path, theirs), values);

    public static readonly StartupCheck Uncomposed = new("Operations",
        "{0} maps the Host's paths in a host that composes no Levee operations, so nothing holds them apart from the app's own "
        + "endpoints as it starts (nor answers what they're for). Fix: compose them before it builds, "
        + "builder.Services.AddLeveeOperations(builder.Configuration), and map after.");

    /// <summary>The app's endpoints, once the Host has built them, held apart from those Levee maps, run by its unit of work's package.</summary>
    public static void CheckedOnceStarted(IEndpointRouteBuilder endpoints, string mapping)
    {
        if (endpoints.ServiceProvider.GetService<LeveeOptions>() is null || !RouteClashes.CheckOnceStarted(endpoints, mapping, _ => []))
        {
            throw new InvalidOperationException(HostPaths.Uncomposed.Format(mapping));
        }
    }

    /// <summary>The Host's paths, as the app composed them, each refused unless it's a path of the Host's own.</summary>
    public static LeveePaths Checked(IEndpointRouteBuilder endpoints)
    {
        var paths = endpoints.ServiceProvider.GetService<LeveeOptions>()?.Paths ?? new LeveePaths();
        var defaults = new LeveePaths();
        (string Name, string Path, string Default)[] all =
        [
            (nameof(paths.Operations), paths.Operations, defaults.Operations),
            (nameof(paths.Live), paths.Live, defaults.Live),
            (nameof(paths.Ready), paths.Ready, defaults.Ready),
        ];
        foreach (var (name, path, original) in all)
        {
            if (AppPaths.Problem(path) is { } problem)
            {
                throw new InvalidOperationException(HostPaths.NotAPath.Format(name, path is null ? "unset" : $"\"{path}\"", problem, original));
            }
        }
        // The operations own every path beneath theirs (an operation's name, its events); a probe is one route alone.
        foreach (var one in all)
        {
            if (all.FirstOrDefault(o => o.Name != one.Name && (o.Name == nameof(paths.Operations) ? AppPaths.Within(one.Path, o.Path)
                : string.Equals(one.Path, o.Path, StringComparison.OrdinalIgnoreCase))) is { Name: not null } other)
            {
                // The Fix names the one the app moved from Levee's default, never the one it left alone.
                var (moved, met) = one.Path == one.Default && other.Path != other.Default ? (other, one) : (one, other);
                throw new InvalidOperationException(HostPaths.Overlapping.Format(moved.Name, moved.Path, met.Name, met.Path));
            }
        }
        return paths;
    }
}
