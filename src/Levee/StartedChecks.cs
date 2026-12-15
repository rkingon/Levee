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
    private int _ran;

    /// <summary>Where a Host's, a web's or a provider's composition registers them, so the calls that map find them.</summary>
    public static IServiceCollection Register(IServiceCollection services)
    {
        services.TryAddSingleton<StartedChecks>();
        return services;
    }

    // A call that maps may be made more than once, and a web, its sign-in and the Host may each add one, run once between them.
    public void Add(string key, Func<IServiceProvider, IEnumerable<string>> check) => _checks.TryAdd(key, check);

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
/// An endpoint Levee maps, as its metadata (or a path Levee answers before any endpoint): its refusal of an endpoint of the
/// app's that answers it too, a <see cref="StartupCheck"/>'s message naming the setting that moves it, given the path and the
/// app's endpoint. A route with parameters names the values it's asked with (an operation's name, a resource's path), each
/// making it a literal path an app's endpoint may be mapped at too; one that names none is never compared.
/// </summary>
internal sealed class LeveeRoute(Func<string, string, string> refusal, Func<IServiceProvider, IEnumerable<IReadOnlyDictionary<string, string>>>? values = null)
{
    public string Refusal(string path, string theirs) => refusal(path, theirs);

    public IEnumerable<IReadOnlyDictionary<string, string>>? Values(IServiceProvider services) => values?.Invoke(services);
}
