using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace Levee;

/// <summary>
/// A check of what only the running process can see (its database, connected as its own role), made as a Host starts. A
/// package registers its own with <see cref="StartChecks.Add"/>; a problem it finds is a <see cref="StartupCheck"/>'s message.
/// </summary>
internal interface ILeveeStartCheck
{
    /// <summary>What's wrong, each with its fix; none when it holds. Runs in a DI scope of its own.</summary>
    Task<IReadOnlyList<string>> ProblemsAsync(IServiceProvider services, CancellationToken ct);

    /// <summary>
    /// Run before every other check, and a problem it finds refuses the start before they run: one that connects would
    /// otherwise log in over what this one refuses (an unverified connection, handed the role's password).
    /// </summary>
    bool Gates => false;
}

/// <summary>
/// Every <see cref="ILeveeStartCheck"/>, and the app's <see cref="IStartCheck"/>s, run once as a Host starts, before any hosted service: the unit of work's package runs
/// them. A Host that's built but never started (a test resolving the dispatcher, EF's
/// design-time tools) runs none of them, and its first operation still checks what it reaches.
/// </summary>
internal static class StartChecks
{
    public static IServiceCollection Add(IServiceCollection services, ILeveeStartCheck check)
    {
        services.TryAddEnumerable(ServiceDescriptor.Singleton(check));
        services.TryAddSingleton<Ran>();
        return services;
    }

    public static async Task RunAsync(IServiceProvider services, CancellationToken ct)
    {
        // Each package that needs them registers a runner (Levee.EntityFrameworkCore's, Levee.Http's): the first runs them.
        if (services.GetService<Ran>() is { } ran && !ran.First())
        {
            return;
        }
        // A Tool's is the owner's work, on the database it's about to migrate: as its port settings are, what it reaches is
        // checked only where it runs an operation.
        if (LeveeRoleAttribute.IsTool(System.Reflection.Assembly.GetEntryAssembly()))
        {
            return;
        }
        var scopes = services.GetRequiredService<IServiceScopeFactory>();
        var log = services.GetService<ILoggerFactory>()?.CreateLogger("Levee") ?? Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance;
        var checks = services.GetServices<ILeveeStartCheck>().ToList();
        foreach (var gates in new[] { true, false })
        {
            var problems = new List<string>();
            foreach (var check in checks.Where(c => c.Gates == gates))
            {
                await using var scope = OwnedScope.Of(scopes, log, "Levee's start checks");
                problems.AddRange(await check.ProblemsAsync(scope.ServiceProvider, ct));
            }
            if (!gates)
            {
                problems.AddRange(await AppsAsync(scopes, log, ct));
            }
            if (problems.Count > 0)
            {
                // The app's role and the jobs role may each find the same problem.
                throw new InvalidOperationException(string.Join(" ", problems.Distinct(StringComparer.Ordinal)));
            }
        }
    }

    /// <summary>
    /// The app's and its modules' checks (<see cref="IStartCheck"/>), once Levee's gates hold: an app check reaching the
    /// database would otherwise reach it over what a gate refuses. Resolved once, in one scope, so each is made once.
    /// </summary>
    private static async Task<IReadOnlyList<string>> AppsAsync(IServiceScopeFactory scopes, ILogger log, CancellationToken ct)
    {
        await using var scope = OwnedScope.Of(scopes, log, "the app's start checks");
        var problems = new List<string>();
        foreach (var check in scope.ServiceProvider.GetServices<IStartCheck>())
        {
            problems.AddRange((await check.ProblemsAsync(ct)).Select(p => p.ToString()));
        }
        return problems;
    }

    private sealed class Ran
    {
        private int _ran;

        public bool First() => Interlocked.Exchange(ref _ran, 1) == 0;
    }
}
