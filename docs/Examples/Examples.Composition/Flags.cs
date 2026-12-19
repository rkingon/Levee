using Levee;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Examples.Composition;

// begin-snippet: flag-source
// The app's own flag service (here its configuration, Rollouts:<flag> naming the tenants it's on for; FeatureManagement's
// IFeatureManager or OpenFeature's client fits the same way): a flag it names it decides, one it doesn't it leaves to Levee.Plans.
internal sealed class RolloutFlags(IReadOnlyDictionary<string, string[]> rollouts) : IFlagSource
{
    public ValueTask<bool?> IsOnAsync(string flag, string partition, CancellationToken ct) =>
        ValueTask.FromResult(rollouts.TryGetValue(flag, out var tenants) ? tenants.Contains(partition, StringComparer.Ordinal) : (bool?)null);
}

public static class FlagComposition
{
    public static IServiceCollection AddRolloutFlags(this IServiceCollection services, IConfiguration configuration) =>
        services.AddSingleton<IFlagSource>(new RolloutFlags(configuration.GetSection("Rollouts").GetChildren()
            .ToDictionary(c => c.Key, c => (c.Value ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries), StringComparer.Ordinal)));
}
// end-snippet
