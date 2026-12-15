using System.Collections.Concurrent;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Levee;

/// <summary>
/// Checks of what a Host composes only once it's built: its endpoints, every one mapped, which a call that maps adds its
/// check for (whatever builder it's given), since nothing is registered once the app is built. Run once as the Host has
/// started, before it's taken as started, so a problem fails <c>StartAsync</c> whatever the host does with an error building
/// its pipeline: by the unit of work's package (Levee.EntityFrameworkCore's, Levee.Http's), a web's and sign-in's, since
/// Levee's core holds no hosting. A problem is a <see cref="StartupCheck"/>'s message.
/// </summary>
internal sealed class StartedChecks
{
    private readonly ConcurrentDictionary<string, Func<IServiceProvider, IEnumerable<string>>> _checks = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<object, byte> _mappedOn = new(ReferenceEqualityComparer.Instance);
    private int _ran;

    /// <summary>Where a Host's, a web's or a provider's composition registers them, so the calls that map find them.</summary>
    public static IServiceCollection Register(IServiceCollection services)
    {
        services.TryAddSingleton<StartedChecks>();
        return services;
    }

    // A call that maps may be made more than once, and a web, its sign-in and the Host may each add one, run once between them.
    public void Add(string key, Func<IServiceProvider, IEnumerable<string>> check) => _checks.TryAdd(key, check);

    /// <summary>Each builder a check of Levee's endpoints was added for, so a check across the Host's every table can tell which a route is in.</summary>
    public IEnumerable<object> MappedOn => _mappedOn.Keys;

    public void Mapped(object builder) => _mappedOn.TryAdd(builder, 0);

    /// <summary>Runs every check the first time a runner asks, and throws their problems, each once.</summary>
    public static Task RunAsync(IServiceProvider services)
    {
        if (services.GetService<StartedChecks>() is not { } checks || Interlocked.Exchange(ref checks._ran, 1) == 1)
        {
            return Task.CompletedTask;
        }
        var problems = checks._checks.Values.SelectMany(check => check(services)).Distinct(StringComparer.Ordinal).ToList();
        return problems.Count > 0 ? throw new InvalidOperationException(string.Join(" ", problems)) : Task.CompletedTask;
    }
}

/// <summary>
/// An endpoint Levee maps, as its metadata (or a path Levee answers before any endpoint): its refusal of another endpoint
/// that answers it too, a <see cref="StartupCheck"/>'s message naming the setting that moves it, given the path and the
/// other endpoint; and <paramref name="moved"/>, how the app moves it, named when another of Levee's refusals names it. A route
/// with parameters names the values it's asked with (an operation's name), so a route that takes one of them, and only one,
/// is found; or what a parameter takes (<see cref="Takes"/>, a connection's Guid), so one that takes none of them isn't.
/// </summary>
internal sealed class LeveeRoute(string moved, Func<string, string, string> refusal, Func<IServiceProvider, IEnumerable<IReadOnlyDictionary<string, string>>>? values = null)
{
    /// <summary>How the app moves it, as a clause (<c>moved by ...</c>): an endpoint moved by the same setting answers its own path.</summary>
    public string Moved => moved;

    /// <summary>What a parameter is asked with, by its name, where the route takes more than Levee answers (a row's connection, a Guid as its key is written).</summary>
    public IReadOnlyDictionary<string, Func<string, bool>> Takes { get; init; } = new Dictionary<string, Func<string, bool>>();

    public string Refusal(string path, string theirs) => refusal(path, theirs);

    public IEnumerable<IReadOnlyDictionary<string, string>>? Values(IServiceProvider services) => values?.Invoke(services);
}
