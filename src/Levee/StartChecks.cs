using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace Levee;

/// <summary>
/// A check of what only the running process can see (its database, connected as its own role), made as a Host starts. A
/// package registers its own with <see cref="StartChecks.Add"/>; a problem it finds is a <see cref="StartupCheck"/>'s message.
/// </summary>
internal interface IStartCheck
{
    /// <summary>What's wrong, each with its fix; none when it holds. Runs in a DI scope of its own.</summary>
    Task<IReadOnlyList<string>> ProblemsAsync(IServiceProvider services, CancellationToken ct);

    /// <summary>
    /// Whether it reads through what the other checks hold (a table they find missing, a role they find ungranted), so it runs
    /// only once they all hold: its own failure there would be theirs, said less clearly.
    /// </summary>
    bool AfterTheRest => false;
}

/// <summary>
/// Every <see cref="IStartCheck"/>, run once as a Host starts, before any hosted service: the unit of work's package runs
/// them, since Levee's core holds no hosting. A Host that's built but never started (a test resolving the dispatcher, EF's
/// design-time tools) runs none of them, and its first operation still checks what it reaches.
/// </summary>
internal static class StartChecks
{
    public static IServiceCollection Add(IServiceCollection services, IStartCheck check)
    {
        services.TryAddEnumerable(ServiceDescriptor.Singleton(check));
        return services;
    }

    public static async Task RunAsync(IServiceProvider services, CancellationToken ct)
    {
        // A Tool's is the owner's work, on the database it's about to migrate: as its port settings are, what it reaches is
        // checked only where it runs an operation.
        if (LeveeRoleAttribute.IsTool(System.Reflection.Assembly.GetEntryAssembly()))
        {
            return;
        }
        var scopes = services.GetRequiredService<IServiceScopeFactory>();
        var log = services.GetService<ILoggerFactory>()?.CreateLogger("Levee") ?? Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance;
        var problems = new List<string>();
        var checks = services.GetServices<IStartCheck>().ToList();
        foreach (var check in checks.Where(c => !c.AfterTheRest).Concat(checks.Where(c => c.AfterTheRest)))
        {
            if (check.AfterTheRest && problems.Count > 0)
            {
                break;
            }
            await using var scope = OwnedScope.Of(scopes, log, "Levee's start checks");
            problems.AddRange(await check.ProblemsAsync(scope.ServiceProvider, ct));
        }
        if (problems.Count > 0)
        {
            throw new InvalidOperationException(string.Join(" ", problems));
        }
    }
}
